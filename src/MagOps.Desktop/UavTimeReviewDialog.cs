using MagOps.Infrastructure.Services;
using static MagOps.Desktop.FieldClockControls;

namespace MagOps.Desktop;

internal sealed class UavTimeReviewDialog : Form
{
    private readonly ComboBox files = Choice("uavFiles","机载来源",405);
    private readonly ComboBox filter = Choice("uavFilter","记录筛选",220);
    private readonly Label summary = Note("uavSummary");
    private readonly Label clock = Note("uavClock");
    private readonly Label status = Note("uavStatus");
    private readonly DataGridView table = Table("uavRows","按源记录顺序的机载观察");
    private readonly TimeZoneInfo projectTime;
    private readonly FieldMagFileScan[] origins;
    private readonly FieldMagFolderAnalysis data;
    private readonly NumericUpDown target = new() { Name="time.uavIndex", AccessibleName="定位原记录号",
        Minimum=1, Maximum=int.MaxValue, Width=132, Anchor=AnchorStyles.Left };
    private readonly Button jump;
    private readonly Button reload;
    private CancellationTokenSource? pending;
    private IReadOnlyList<UavClockReading> raw = [];
    private readonly List<int> visible = [];
    private readonly HashSet<int> eligible = [];

    public UavTimeReviewDialog(FieldMagFolderAnalysis analysis,TimeZoneInfo projectTimeZone)
    {
        data = analysis;
        projectTime = projectTimeZone;
        origins = analysis.Files.Where(s=>s.UavAcquisitionSession != null)
            .OrderBy(s=>s.Path,StringComparer.OrdinalIgnoreCase).ToArray();
        Name="field.uavDialog";
        Text="机载时间与原始记录核对";
        Font=UiTheme.BodyFont;
        AutoScaleMode=AutoScaleMode.Dpi;
        AutoScaleDimensions=new SizeF(96,96);
        StartPosition=FormStartPosition.CenterParent;
        MinimumSize=new Size(730,485);
        ClientSize=new Size(1100,630);
        BackColor=UiTheme.Workspace;
        ShowInTaskbar=false;
        var panel=new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(12), RowCount=7, ColumnCount=1 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<7;i++)panel.RowStyles.Add(i==4?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
        var top=Flow();
        var title=Note("uavTitle");
        title.Text="机载时钟";
        title.Font=UiTheme.SectionFont;
        title.ForeColor=UiTheme.Accent;
        var duplicateNames=origins.GroupBy(o=>Path.GetFileName(o.Path),StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Skip(1).Any()).Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var scan in origins)
        {
            string name=Path.GetFileName(scan.Path);
            files.Items.Add(duplicateNames.Contains(name)?scan.Path:name);
        }
        reload=UiComponents.Button("重新核对",async (_,_)=>await LoadFileAsync(),UiButtonRole.Subtle);
        reload.Name="time.uavReload";
        top.Controls.AddRange([title,files,reload]);
        panel.Controls.Add(top,0,0);
        panel.Controls.Add(summary,0,1);
        panel.Controls.Add(clock,0,2);
        var options=Flow();
        filter.Items.AddRange(["全部原始观察","同秒第 2 条及以后","本文件同值重复","一行多条记录","零磁值或缺状态","时间待核","源时钟回跳","非日变候选"]);
        filter.SelectedIndex=0;
        filter.SelectedIndexChanged+=(_,_)=>FilterRows();
        jump=UiComponents.Button("定位原记录号",(_,_)=>Jump(),UiButtonRole.Subtle);
        jump.Name="time.uavJump";
        options.Controls.AddRange([filter,target,jump]);
        panel.Controls.Add(options,0,3);
        Columns(table,("记录号",75),("原行 / 条",86),("原日期",100),("原时刻",120),("同秒序",74),
            ("UTC",164),("项目时间",164),("磁场 nT",97),("信号",68),("状态",56),("日变候选",80),
            ("记录说明",175),("分辨率 ms",103),("原偏移",87),("偏移分钟",87),("起始列",65));
        table.VirtualMode=true;
        table.CellValueNeeded+=DisplayCell;
        panel.Controls.Add(table,0,4);
        panel.Controls.Add(status,0,5);
        var end=Flow();
        var close=UiComponents.Button("关闭",(_,_)=>Close(),UiButtonRole.Subtle);
        close.Name="time.uavClose";
        CancelButton=close;
        var hint=Note("uavHint");
        hint.Text="原始顺序。日变候选按规范点及传感器状态统计，实际匹配还需基站覆盖。未推算亚秒。";
        end.Controls.AddRange([close,hint]);
        panel.Controls.Add(end,0,6);
        Controls.Add(panel);
        void Fit()
        {
            var max=new Size(Math.Max(300,panel.ClientSize.Width-panel.Padding.Horizontal-24),0);
            foreach(var label in new[]{summary,clock,status})label.MaximumSize=max;
            hint.MaximumSize=new Size(Math.Max(260,max.Width-close.Width-20),0);
        }
        panel.ClientSizeChanged+=(_,_)=>Fit();
        files.SelectedIndexChanged+=async (_,_)=>await LoadFileAsync();
        Shown+=(_,_)=>
        {
            var room=Screen.FromControl(this).WorkingArea;
            int width=Math.Min(room.Width-12,LogicalToDeviceUnits(1130));
            int height=Math.Min(room.Height-12,LogicalToDeviceUnits(620));
            Bounds=new Rectangle(room.Left+(room.Width-width)/2,room.Top+(room.Height-height)/2,width,height);
            Fit();
            // Fixed widths are measured with the actual DPI font. A time suffix must
            // not disappear behind an ellipsis when comparing fractional seconds.
            string[] examples = ["9999999","999999 / 12","2026/12/31","23:59:59.9999999","999",
                "23:59:59.9999999","23:59:59.9999999","99999.9999","999.99","FAIL","是",
                "同值于 #999999","0.0001","UTC+08:00","-840","9999"];
            foreach(DataGridViewColumn column in table.Columns)
            {
                int measured = Math.Max(TextRenderer.MeasureText(column.HeaderText,UiTheme.BodyBoldFont).Width,
                    TextRenderer.MeasureText(examples[column.Index],table.Font).Width);
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                column.Width = Math.Max(column.MinimumWidth,measured+LogicalToDeviceUnits(12));
            }
            table.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
            table.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
            if(origins.Length>0)files.SelectedIndex=0;
        };
        FormClosing+=(_,_)=>pending?.Cancel();
        Disposed+=(_,_)=>pending?.Cancel();
    }
    private async Task LoadFileAsync()
    {
        if (files.SelectedIndex < 0 || IsDisposed) return;
        using var run = new CancellationTokenSource();
        var previous = pending;
        pending = run;
        try
        {
            previous?.Cancel();
            var source = origins[files.SelectedIndex];
            var s=source.UavAcquisitionSession!;
            raw=[];
            eligible.Clear();
            FilterRows();
            filter.Enabled=target.Enabled=jump.Enabled=reload.Enabled=false;
            summary.Text=$"{s.InstrumentModel} {Serial(s.InstrumentSerialNumber)}    ·    原始 {s.RawRecordCount:N0} 条    " +
                $"规范点 {s.CanonicalRecordCount:N0}    合并同值 {s.ExactDuplicateCount:N0}   隔离 {s.PendingRecordCount:N0}   " +
                $"多记录行 {s.MergedLineCount:N0}   可疑零值 {s.SuspiciousZeroCount:N0}";
            clock.ForeColor=s.ReferenceStatus==FieldMagTimeReferenceStatus.ExplicitUtc?UiTheme.Accent:UiTheme.Warning;
            clock.Text=$"{s.Evidence}    ·    项目时区 {projectTime.Id}    ·    " +
                (s.WholeSecondOnly?"整秒时标":"按原文精度")+$"    同秒多条涉及 {s.SameSecondRecordCount:N0} 条";
            status.ForeColor=UiTheme.TextSecondary;
            status.Text="正在核对原文件指纹和记录顺序…";
            var result = await Task.Run(() =>
            {
                var rows=FieldMagDataService.ReadUavSession(source,run.Token);
                var ids=data.UavSamples.Where(x=>x.SourceFile.Equals(source.Path,StringComparison.OrdinalIgnoreCase) &&
                    FieldMagCoverageService.IsEligibleRover(x)).Select(x=>x.SourceRecord).ToArray();
                return (rows,ids);
            },run.Token);
            if (run.IsCancellationRequested || IsDisposed) return;
            raw=result.rows;
            eligible.UnionWith(result.ids);
            filter.Enabled=target.Enabled=jump.Enabled=raw.Count!=0;
            target.Maximum=Math.Max(1,raw.Count);
            target.Value=1;
            FilterRows();
        }
        catch(OperationCanceledException) when (run.IsCancellationRequested) { }
        catch(Exception ex)
        {
            if (run.IsCancellationRequested || IsDisposed) return;
            status.ForeColor=UiTheme.Warning;
            status.Text="无法查阅原记录。"+ex.Message;
        }
        finally
        {
            if (pending==run)
            {
                pending=null;
                if(!IsDisposed && !run.IsCancellationRequested)reload.Enabled=true;
            }
        }
    }

    private void FilterRows()
    {
        visible.Clear();
        table.RowCount=0;
        for(int i=0;i<raw.Count;i++)
        {
            var r=raw[i];
            if (filter.SelectedIndex switch
            {
                1=>r.SameSecondOrdinal>1,
                2=>r.DuplicateOfSourceRecord.HasValue,
                3=>r.TimeQualityFlags.Contains("MULTIPLE_RECORDS_ON_LINE"),
                4=>r.MagneticFieldNt==0 || string.IsNullOrWhiteSpace(r.SensorStatus),
                5=>r.TimestampUtc==null,
                6=>r.TimeQualityFlags.Contains("SOURCE_CLOCK_ROLLBACK"),
                7=>!eligible.Contains(r.SourceRecord),
                _=>true
            })visible.Add(i);
        }
        table.RowCount=visible.Count;
        status.ForeColor=UiTheme.TextSecondary;
        status.Text=$"显示 {visible.Count:N0} / {raw.Count:N0} 条    ·    本文件日变候选 {eligible.Count:N0} 点    ·    同值记录保留源序号，不能据此断定重复采集。";
    }

    private void Jump()
    {
        int index=(int)target.Value-1;
        if ((uint)index >= (uint)raw.Count)return;
        filter.SelectedIndex=0;
        table.CurrentCell=table.Rows[index].Cells[0];
        table.FirstDisplayedScrollingRowIndex=index;
    }

    private static string Quality(UavClockReading r) => string.Join("、",r.TimeQualityFlags.Select(flag=>flag switch
    {
        "EXACT_REPEAT"=>$"同值于 #{r.DuplicateOfSourceRecord}", "MISSING_SENSOR_STATUS"=>"缺状态",
        "INVALID_SOURCE_CLOCK"=>"时刻非法", "INVALID_SOURCE_OFFSET"=>"偏移非法", "MULTIPLE_RECORDS_ON_LINE"=>"一行多条",
        "SOURCE_CLOCK_ROLLBACK"=>"时钟回跳", "SUSPICIOUS_ZERO_MAG"=>"零磁值", "CONFLICTING_TIME_BASIS"=>"时区冲突",
        "UNVERIFIED_TIME_BASIS"=>"时基未核", "AMBIGUOUS_RECORD_BOUNDARY"=>"记录边界待核", _=>flag
    }));

    private void DisplayCell(object? sender,DataGridViewCellValueEventArgs e)
    {
        if((uint)e.RowIndex >= (uint)visible.Count || (uint)visible[e.RowIndex] >= (uint)raw.Count)return;
        var r=raw[visible[e.RowIndex]];
        e.Value=e.ColumnIndex switch
        {
            0=>r.SourceRecord, 1=>$"{r.SourceLine} / {r.RecordInLine}", 2=>r.RawDateText, 3=>r.RawTimeText,
            4=>r.SameSecondOrdinal==0?null:r.SameSecondOrdinal, 5=>r.TimestampUtc is { } stamp ? Utc(stamp):"待核",
            6=>r.TimestampUtc is { } utc ? FormatClock(TimeZoneInfo.ConvertTime(utc,projectTime).DateTime):"待核",
            7=>r.MagneticFieldNt, 8=>r.Signal, 9=>r.SensorStatus, 10=>eligible.Contains(r.SourceRecord)?"是":"否",
            11=>Quality(r), 12=>r.SourceTimeResolutionMs.ToString("G7"), 13=>r.RawOffsetText,
            14=>r.SourceUtcOffsetMinutes, 15=>r.SourceColumn, _=>null
        };
    }
}
