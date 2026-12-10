using System.Windows;
using MagOps.Core.Domain;
using Wpf = System.Windows.Controls;
using UI = MagOps.Desktop.NativeWpf.Project.NativeProjectUi;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private readonly Dictionary<string, Window> _nativeFieldRecordWindows = new(StringComparer.Ordinal);

    private void ShowNativeFieldRecordWindow(Window owner, string key, string title)
    {
        if (_nativeFieldRecordWindows.TryGetValue(key, out var existing))
        {
            existing.Activate();
            return;
        }

        switch (key)
        {
            case "flights":
                OpenNativeFieldRecordWindow(owner, key, title, () => _fieldwork.ListFlights(Root), row => row.BatchId,
                    UI.Table(title, ("架次", nameof(FlightBatchRecord.BatchId), .9), ("日期", nameof(FlightBatchRecord.Date), .9),
                        ("工区", nameof(FlightBatchRecord.Workarea), 1), ("飞行器", nameof(FlightBatchRecord.Aircraft), .85),
                        ("磁力仪", nameof(FlightBatchRecord.Magnetometer), .85), ("日变站", nameof(FlightBatchRecord.BaseStation), .85),
                        ("航线版本", nameof(FlightBatchRecord.RouteVersion), .9), ("操作人", nameof(FlightBatchRecord.Operator), .8),
                        ("状态", nameof(FlightBatchRecord.Status), .85), ("结果", nameof(FlightBatchRecord.Result), 1),
                        ("备注", nameof(FlightBatchRecord.Notes), 1)),
                    ("新增架次", _ => AddFlight()),
                    ("更新所选架次", row =>
                    {
                        if (row is null) throw new InvalidOperationException("请先选择飞行架次。");
                        UpdateFlight(row);
                    }));
                break;
            case "base":
                OpenNativeFieldRecordWindow(owner, key, title, () => _fieldwork.ListBaseStations(Root), row => row.RecordId,
                    UI.Table(title, ("日期", nameof(BaseStationLogRecord.Date), 1), ("站号", nameof(BaseStationLogRecord.StationId), .85),
                        ("位置", nameof(BaseStationLogRecord.Site), 1.3), ("经度", nameof(BaseStationLogRecord.Longitude), 1),
                        ("纬度", nameof(BaseStationLogRecord.Latitude), 1), ("高程(m)", nameof(BaseStationLogRecord.ElevationM), .9),
                        ("坐标系", nameof(BaseStationLogRecord.Crs), .9), ("状态", nameof(BaseStationLogRecord.Status), .9),
                        ("备注", nameof(BaseStationLogRecord.Notes), 1.4)),
                    ("刷新记录", _ => RefreshFieldwork()));
                break;
            case "daily":
                OpenNativeFieldRecordWindow(owner, key, title, () => _fieldwork.ListDailyLogs(Root), row => row.LogId,
                    UI.Table(title, ("日期", nameof(DailyLogRecord.Date), 1), ("天气", nameof(DailyLogRecord.Weather), .9),
                        ("地点", nameof(DailyLogRecord.Site), 1.2), ("交接状态", nameof(DailyLogRecord.HandoffStatus), 1),
                        ("备注", nameof(DailyLogRecord.Notes), 1.8), ("更新时间", nameof(DailyLogRecord.UpdatedAt), 1.2)),
                    ("新增/更新日志", _ => SaveDailyLog()), ("执行所选日 QC", _ => RunDailyQc()));
                break;
            case "issues":
                OpenNativeFieldRecordWindow(owner, key, title, () => _fieldwork.ListIssues(Root), row => row.IssueId,
                    UI.Table(title, ("编号", nameof(IssueRecord.IssueId), .8), ("问题", nameof(IssueRecord.Title), 1.2),
                        ("严重程度", nameof(IssueRecord.Severity), .8), ("影响", nameof(IssueRecord.Impact), 1.25),
                        ("临时措施", nameof(IssueRecord.TemporaryMeasure), 1.25), ("负责人", nameof(IssueRecord.Owner), .8),
                        ("状态", nameof(IssueRecord.Status), .8), ("备注", nameof(IssueRecord.Notes), 1.1)),
                    ("新增问题", _ => AddIssue()),
                    ("更新所选问题", row =>
                    {
                        if (row is null) throw new InvalidOperationException("请先选择问题记录。");
                        UpdateIssue(row);
                    }));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(key), key, "未知的外业记录窗口。");
        }
    }

    private void OpenNativeFieldRecordWindow<T>(Window owner, string key, string title,
        Func<List<T>> read, Func<T, string> identity, Wpf.DataGrid table,
        params (string Title, Action<T?> Execute)[] operations)
        where T : class
    {
        string capturedRoot = Root;
        var host = new Wpf.DockPanel { Margin = new Thickness(15, 10, 15, 15) };
        var window = UI.CreateDialog(owner, title, host, 1080, 660);
        var header = UI.Text(title, 23, true);
        Wpf.DockPanel.SetDock(header, Wpf.Dock.Top);
        host.Children.Add(header);
        var tools = new List<UIElement>();
        foreach (var (label, execute) in operations)
            tools.Add(UI.Button(label, () => RunOperation(label, execute, table.SelectedItem as T), tools.Count == 0));
        var commands = UI.Commands(tools.ToArray());
        Wpf.DockPanel.SetDock(commands, Wpf.Dock.Top);
        host.Children.Add(commands);
        host.Children.Add(UI.Card(table));

        _nativeFieldRecordWindows.Add(key, window);
        window.Closed += (_, _) => _nativeFieldRecordWindows.Remove(key);
        window.Activated += (_, _) => Reload();
        Reload();
        window.Show();

        void Reload()
        {
            if (!Root.Equals(capturedRoot, StringComparison.OrdinalIgnoreCase))
            {
                window.Close();
                return;
            }
            var id = table.SelectedItem is T selected ? identity(selected) : null;
            var records = read();
            table.ItemsSource = records;
            table.SelectedItem = records.FirstOrDefault(row => identity(row) == id);
        }

        void RunOperation(string operation, Action<T?> execute, T? record)
        {
            if (!Root.Equals(capturedRoot, StringComparison.OrdinalIgnoreCase))
            {
                window.Close();
                return;
            }
            RunUi(operation, () => execute(record));
            Reload();
        }
    }
}
