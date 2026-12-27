using static MagOps.Desktop.FieldClockControls;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class FieldClockDecisionDialog
{
    private string Scope(FieldMagClockDecision choice)
    {
        var session=current.Sessions.FirstOrDefault(s=>s.Session.AcquisitionSessionId==choice.AcquisitionSessionId);
        string name=choice.Target==FieldMagClockTarget.DevicePeriod?"设备期间":session==null
            ?"会话 "+choice.AcquisitionSessionId?[..Math.Min(18,choice.AcquisitionSessionId.Length)]
            :$"{Path.GetFileName(session.SourceFile)} 第 {session.Session.Ordinal} 段";
        return $"{name}  ·  {Serial(choice.InstrumentSerialNumber)}  {choice.From:yyyy-MM-dd} 至 {choice.Through:yyyy-MM-dd}";
    }

    private void InitializeRows()
    {
        Columns(affected,("来源",135),("设备",99),("段",40),("原时区",133),("新时区",133),
            ("复算起点 UTC",160),("复算终点 UTC",160),("有效基站点",115),("依据",190));
        Columns(coverage,("范围",90),("作业日",106),("机载文件",182),("有效",85),("原覆盖",86),("新覆盖",86),
            ("新增",77),("失去",77),("首个失去记录",113),("原因",148));
        Columns(history,("修订",61),("状态",90),("记录时间 UTC",177),("目标",310),("偏移",112),("依据",215),("决定编号",231));
        var active=policy.Active.Select(a=>a.DecisionId).ToHashSet();
        foreach(var item in policy.History.Reverse())
        {
            int i=history.Rows.Add(item.Revision,item.IsWithdrawal?"撤回":active.Contains(item.DecisionId)?"已选择":"已替代",
                Utc(item.RecordedAtUtc),Scope(item),item.IsWithdrawal?"—":Offset(item.OffsetMinutes!.Value),item.Reason,item.DecisionId);
            history.Rows[i].Cells[3].ToolTipText=item.AcquisitionSessionId??"仪器与设备日期";
        }
    }

    private void Working(bool value)
    {
        busy=value;
        foreach(var c in new Control[]{target,offset,minutes,prior,from,through,reason,preview})c.Enabled=!value;
        accept.Enabled=!value && ready!=null;
        apply.Enabled=accept.Enabled && accept.Checked;
    }

    private async Task PreviewAsync()
    {
        if(busy)return;
        var token=lifetime.Token;
        ClearPreview();
        Working(true);
        outcome.ForeColor=UiTheme.Accent;
        outcome.Text="正在校验采集文件，按设备日期换算 UTC 并重算实际覆盖…";
        try
        {
            var draft=Candidate();
            var result=await Task.Run(()=>evaluate(draft,token),token);
            if(token.IsCancellationRequested || IsDisposed)return;
            Describe(draft,result);
            ready=result;
        }
        catch(Exception ex) { if(!IsDisposed && !token.IsCancellationRequested) Error(ex); }
        finally { if(!IsDisposed && !token.IsCancellationRequested)Working(false); }
    }

    private async Task CommitAsync()
    {
        if(busy || ready is not { } evaluation || !accept.Checked)return;
        var token=lifetime.Token;
        Working(true);
        outcome.Text="正在复核采集文件及工区决定版本…";
        try
        {
            await Task.Run(()=>evaluation.Verify(token),token);
            if(token.IsCancellationRequested || IsDisposed)return;
            evaluation.Apply();
            DialogResult=DialogResult.OK;
        }
        catch(Exception ex) { if(!IsDisposed && !token.IsCancellationRequested)Error(ex); }
        finally { if(!IsDisposed && !token.IsCancellationRequested)Working(false); }
    }

    private void Error(Exception ex)
    {
        ClearPreview();
        outcome.Text=ex.Message;
        outcome.ForeColor=UiTheme.Warning;
    }

    private static string Display(FieldMagClockSessionApplication s) =>
        !s.IsSelectedSource?"未纳入":s.AppliedOffsetMinutes is not int value?"日期待核":
        !s.Resolution.CanApply?"默认 UTC+0":(s.Resolution.Status==FieldMagClockStatus.DevicePeriod?"期间 ":"会话 ")+Offset(value);

    private void Describe(FieldMagClockPolicy draft,FieldClockEvaluation result)
    {
        var comparison=result.Projection;
        var decision=draft.History[^1];
        var last=current.Sessions.ToDictionary(s=>(s.SourceFile,s.Session.AcquisitionSessionId));
        int changes=0;
        foreach(var item in comparison.Sessions)
        {
            var old=last[(item.SourceFile,item.Session.AcquisitionSessionId)];
            bool change=old.Resolution!=item.Resolution || old.EligibleCount!=item.EligibleCount || old.CanonicalCount!=item.CanonicalCount;
            if(change)changes++;
            int row=affected.Rows.Add(Path.GetFileName(item.SourceFile),Serial(item.Session.InstrumentSerialNumber),item.Session.Ordinal,
                Display(old),Display(item),item.StartTimeUtc.HasValue?Utc(item.StartTimeUtc.Value):"—",
                item.EndTimeUtc.HasValue?Utc(item.EndTimeUtc.Value):"—",
                $"{old.EligibleCount:N0} → {item.EligibleCount:N0}",item.Resolution.Explanation);
            affected.Rows[row].Cells[0].ToolTipText=item.SourceFile;
            if(change)affected.Rows[row].Cells[4].Style.ForeColor=UiTheme.Accent;
        }
        string Add(string label,IReadOnlyList<FieldClockCoverageChange> list)
        {
            foreach(var g in list)
            {
                int i=coverage.Rows.Add(label,g.WorkDate.ToString("yyyy-MM-dd"),Path.GetFileName(g.SourceFile),g.Eligible.ToString("N0"),
                    g.Previous.ToString("N0"),g.Current.ToString("N0"),g.Gained.ToString("N0"),g.Lost.ToString("N0"),
                    g.FirstLostRecord?.ToString()??"—",FieldTimeReviewDialog.Reason(g.FirstLostReason));
                coverage.Rows[i].Cells[2].ToolTipText=g.SourceFile;
                if(g.Lost>0)coverage.Rows[i].Cells[7].Style.ForeColor=UiTheme.Warning;
            }
            return list.Count==0?$"{label}无有效机载点":
                $"{label}覆盖 {list.Sum(r=>r.Previous):N0} → {list.Sum(r=>r.Current):N0} / {list.Sum(r=>r.Eligible):N0}，新增 {list.Sum(r=>r.Gained):N0}，失去 {list.Sum(r=>r.Lost):N0}";
        }
        bool same=ReferenceEquals(result.Selected,result.Entire);
        string summary=Add(same?"工区与全量":"工区",result.Selected);
        if(!same)summary+="。"+Add("全量",result.Entire);
        bool caution=changes==0 || result.Entire.Any(r=>r.Lost>0) || !result.Selected.Any(r=>r.Current>0);
        string instruction=decision.IsWithdrawal?"撤回":Offset(decision.OffsetMinutes!.Value);
        outcome.Text=$"{instruction}    会话变化 {changes} 段    ·    {summary}。" +
            (changes==0?"当前时间轴无变化，请检查适用期间和已有会话选择。":"");
        outcome.ForeColor=caution?UiTheme.Warning:UiTheme.Accent;
        notes.Text=string.Join(Environment.NewLine,new[]{
            heading.Text,hint.Text,Scope(decision)+"    "+instruction,
            "设备日期按仪器上的钟面，含首尾两天。UTC 等于设备时刻减已知偏移。只有可靠的授时记录才能核定时区，覆盖优势不能证明钟差为零。",
            "重算整份基站时间轴，按实际日变条件逐点比较。工区为已筛选机载点，全量为生成完整日变时的机载范围。按项目当地作业日分组。",
            "设备期间也适用于之后扫描的同一仪器。会话决定优先。撤回会话后回到未核 UTC+0，不恢复以前的设备设置。",
            "更新后原始文件和已导出批次不变，既有分线与日变需重核。当前工区的人工空间筛选保持不变。",
            summary
        }.Concat(comparison.Warnings));
        pages.SelectedIndex=coverage.RowCount>0?1:0;
    }
}
