using System.Security.Cryptography;
using static MagOps.Desktop.FieldClockControls;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class FieldTimeReviewDialog
{
    private string EffectiveLabel(Entry e)
    {
        var current = applied?.Sessions.FirstOrDefault(x => x.SourceFile == e.Scan.Path &&
            x.Session.AcquisitionSessionId == e.Session.AcquisitionSessionId);
        if (e.Session.RequiresDateReview) return "待核日期";
        if (current is { IsSelectedSource: false }) return "未纳入";
        if (current?.Resolution.CanApply == true && current.AppliedOffsetMinutes is int offset)
            return (current.Resolution.Status == FieldMagClockStatus.DevicePeriod ? "设备期间 " : "会话 ") + Offset(offset);
        return current?.Resolution.Status == FieldMagClockStatus.Withdrawn ? "已撤回，默认 UTC+0" : "待核，默认 UTC+0";
    }

    private void RefreshChoice(bool changedSession)
    {
        if (busy) return;
        if (changedSession)
        {
            originals.RowCount = 0;
            raw = [];
        }
        if (Selected is not { } current) return;
        var s = current.Session;
        scope.Enabled = s.InstrumentSerialNumber.Length > 0;
        if (!scope.Enabled && scope.SelectedIndex != 0) scope.SelectedIndex = 0;
        string flags = string.Join("、",s.TimeQualityFlags.Select(e=>e switch
        {
            "MISSING_DATE"=>"缺日期", "INVALID_DATE_HEADER"=>"日期不合法", "CLOCK_ROLLBACK"=>"回跳待核",
            "CONFLICTING_DATE_HEADERS"=>"日期头冲突", "DATE_RESET_SUSPECTED"=>"跨年代，疑似重置",
            "MIDNIGHT_INFERRED"=>"由顺序推断跨日","EXPLICIT_240000"=>"24 时进位",
            "SUBTICK_PRECISION"=>"源小数秒超过七位","DATE_OUT_OF_RANGE"=>"超出日期范围",_=>e
        }));
        string origin = s.DateSource switch { "SurveyHeader"=>"采集头", "LegacyIdDate"=>"旧式日期头", _=>"未找到采集日期" };
        detail.Text = $"GSM-19T {Serial(s.InstrumentSerialNumber)}   {origin} {s.RawDateText}   " +
            (s.DateHeaderLine is int n ? $"原文件第 {n} 行   " : "") +
            (s.RequiresDateReview ? "日期待核，未用于日变" : "已解析设备日期，" + EffectiveLabel(current)) +
            (flags.Length == 0 ? "" : "    ·    " + flags);
        detail.ForeColor = s.RequiresDateReview ? UiTheme.Warning : UiTheme.TextSecondary;
        gaps.RowCount = 0;
        gapRows.Clear();
        foreach (var grid in new[] {coverage,byFlight,references}) grid.Rows.Clear();
        tabs.SelectedIndex = 0;
        status.ForeColor=UiTheme.TextSecondary;
        status.Text = "范围或参数已变。请选择对应飞行文件，重新对比覆盖。";
    }

    private void SetBusy(bool value)
    {
        busy=value;
        foreach (var control in new Control[] { sessions,scope,flight,extra,calculate,viewSource,manage })
            control.Enabled = !value;
        scope.Enabled &= Selected is { } selected && !string.IsNullOrEmpty(selected.Session.InstrumentSerialNumber);
        minutes.Enabled = !value && extra.Checked;
        tabs.Enabled = !value;
    }

    private async Task PerformAsync(Action<CancellationToken> work,Action apply,string message)
    {
        if (busy || IsDisposed) return;
        SetBusy(true);
        var token = lifetime.Token;
        status.ForeColor = UiTheme.Accent;
        status.Text = message;
        try
        {
            await Task.Run(()=>work(token),token);
            if (!token.IsCancellationRequested && !IsDisposed) apply();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex)
        {
            if (IsDisposed || token.IsCancellationRequested) return;
            status.ForeColor = UiTheme.Warning;
            status.Text = "无法核对。"+ex.Message;
        }
        finally { if (!IsDisposed && !token.IsCancellationRequested) SetBusy(false); }
    }

    private async Task ShowOriginalsAsync()
    {
        if (busy || Selected is not { } current) return;
        IReadOnlyList<GsmClockReading> readings = [];
        raw = [];
        originals.RowCount = 0;
        await PerformAsync(token => readings = FieldMagDataService.ReadGsmSession(current.Scan,current.Session.AcquisitionSessionId,token),
            () =>
            {
                raw=readings;
                originals.RowCount=raw.Count;
                tabs.SelectedIndex=4;
                status.Text=$"原表指纹已核对    {Path.GetFileName(current.Scan.Path)}    {raw.Count:N0} 条。时间列保留设备读数。";
            },"正在核对原文件并读取会话…");
    }

    private async Task CompareAsync()
    {
        if (busy || Selected is not { } current) return;
        string serial = current.Session.InstrumentSerialNumber;
        bool device = scope.SelectedIndex == 1 && serial.Length > 0;
        var members = device ? entries.Where(e => e.Session.InstrumentSerialNumber == serial).ToArray() : [current];
        string[]? selectedFlight = flight.SelectedIndex > 0 ? [flightFiles[flight.SelectedIndex-1]] : null;
        var options = new FieldMagTimeComparisonOptions(extra.Checked ? (int)minutes.Value : null,
            members.Select(m => m.Session.AcquisitionSessionId).Distinct().ToArray(), selectedFlight);
        FieldMagTimeComparison comparison = null!;
        RefreshChoice(false);
        await PerformAsync(token =>
        {
            foreach(var scan in members.Select(m=>m.Scan).DistinctBy(s=>s.Path,StringComparer.OrdinalIgnoreCase))
            {
                using var file = File.OpenRead(scan.Path);
                var digest = SHA256.HashDataAsync(file,token).AsTask().GetAwaiter().GetResult();
                if (!Convert.ToHexString(digest).Equals(scan.SourceContentSha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{Path.GetFileName(scan.Path)} 已变化。请重新扫描后再核对。");
            }
            comparison = FieldMagTimeComparisonService.Compare(analysis,options,token);
        },()=>ShowComparison(comparison,device ? comparison.Devices.Single() : comparison.Sessions.Single()),
            "正在验证来源并按有效机载测点比较覆盖…");
    }

    internal static string Reason(string code) => code switch
    {
        "NO_VALID_BASE_FOR_UTC_DATE"=>"当日无有效基站", "NO_OVERLAP"=>"时段不重叠",
        "NO_BASE_BEFORE"=>"早于基站起点", "NO_BASE_AFTER"=>"晚于基站终点",
        "DUPLICATE_BASE_TIME"=>"基站时刻重复", "BASE_GAP_TOO_LARGE"=>"超出插值间隔",
        "BASE_SESSION_BOUNDARY"=>"跨会话断点", _=>code
    };

    private void ShowComparison(FieldMagTimeComparison data, FieldMagTimeScope chosen)
    {
        foreach (var source in data.References)
        {
            string state = source.Status switch
            {
                FieldMagTimeReferenceStatus.ExplicitUtc=>"显式 UTC",FieldMagTimeReferenceStatus.ConfirmedUtc=>"人工核对",
                FieldMagTimeReferenceStatus.Conflicting=>"时区冲突",FieldMagTimeReferenceStatus.SourceChanged=>"原表已变",
                FieldMagTimeReferenceStatus.SourceUnavailable=>"原表不可用",_=>"待核"
            };
            int row=references.Rows.Add(FileLabel(source.SourceFile),state,source.ReferenceRecords.ToString("N0"),
                source.Records.ToString("N0"),source.Evidence);
            references.Rows[row].Cells[0].ToolTipText=source.SourceFile;
            if (!source.IsReliable) references.Rows[row].Cells[1].Style.ForeColor=UiTheme.Warning;
        }
        foreach(var c in chosen.Candidates)
        {
            string label=Offset(c.OffsetMinutes)+(c.IsManualPreview ? " 试算" : "");
            coverage.Rows.Add(label,Utc(c.FirstUtc),Utc(c.LastUtc),c.ExactRecords.ToString("N0"),
                c.InterpolatedRecords.ToString("N0"),c.MissingRecords.ToString("N0"),c.EligibleRecords.ToString("N0"),
                Percent(c.CoveragePercent));
            foreach(var f in c.Flights)
            {
                string file=FileLabel(f.SourceFile);
                int line = byFlight.Rows.Add(label,file,Utc(f.FirstUtc),Utc(f.LastUtc),f.CoveredRecords.ToString("N0"),
                    f.EligibleRecords.ToString("N0"),Percent(f.CoveragePercent));
                byFlight.Rows[line].Cells[1].ToolTipText=f.SourceFile;
                foreach(var gap in f.Gaps) gapRows.Add((label,f.SourceFile,gap));
            }
        }
        gaps.RowCount = gapRows.Count;
        bool usable = chosen.Status == FieldMagTimeScopeStatus.EvidenceOnly;
        status.ForeColor = usable ? UiTheme.Accent : UiTheme.Warning;
        string outcome = chosen.Status switch
        {
            FieldMagTimeScopeStatus.NoReliableReference=>"无可靠机载参照，请查看「机载参照」。覆盖率未计算。",
            FieldMagTimeScopeStatus.NoEligibleBase=>"无可用的基站记录，请核对质量标记。",
            FieldMagTimeScopeStatus.SourceClockUnavailable=>"原始时钟不完整，请重新扫描。",
            FieldMagTimeScopeStatus.DateReviewRequired=>"日期待核，暂不换算 UTC。可查看原始记录。",
            _=>$"有效机载 {data.EligibleReferenceRecords:N0} 点，按同 UTC 日计算。一个机载文件按一组统计。"
        };
        status.Text = $"基站有效 {chosen.AcceptedBaseRecords:N0} 点    ·    {outcome}" +
            (chosen.PendingDateRecords > 0 ? $"  另有 {chosen.PendingDateRecords:N0} 条日期待核。" : "") +
            (gapRows.Count > 0 ? $"  各方案合计 {gapRows.Count:N0} 段缺口。" : "");
        tabs.SelectedIndex=0;
    }
}
