using System.Globalization;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private async Task ReviewPeriod()
    {
        if (Busy || _session is not {} session) return;
        using var dialog = Popup("指定仪器 十点周期对照", 760, 625);
        dialog.Name = "processing.periodReview";
        var form = new TableLayoutPanel { ColumnCount = 2, RowCount = 7 };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var intro = DialogNote("只读检查当前导入表的 RawMagNt，不采用步骤改正值。请选择同一台 指定仪器 v5.0 的静态和实飞原件。");
        var hint = DialogNote("静态时段按原始 UTC 整秒填写，含开始、不含结束。请选择连续稳定段，时长至少 128 秒且为 32 秒的整数倍。实飞每 402 点独立检查，不跨断点。");
        var footer = DialogNote("仅在两组相位一致且相关系数均大于 0.8 时记录候选增量。仅供核查，不写入处理通道或成图。");
        void Note(Label label,int row)
        {
            form.Controls.Add(label,0,row);
            form.SetColumnSpan(label,2);
        }
        Note(intro,0);
        TextBox Box(string name,string hint) => new() { Name="period."+name, Dock=DockStyle.Top,PlaceholderText=hint };
        var stationary=Box("static","静态试验原始 TXT");
        var flight=Box("flight","实飞原始 TXT，可多选");
        var start=Box("start","开始 UTC   yyyy-MM-dd HH:mm:ss");
        var end=Box("end","结束 UTC   yyyy-MM-dd HH:mm:ss");
        void Pick(TextBox target,bool multiple)
        {
            using var picker=new OpenFileDialog{Multiselect=multiple,Title=multiple?"选择实飞原件":"选择静态试验原件",Filter="光泵原件|*.txt"};
            FileInteractions.For(this,"processing_period").Prepare(picker,session.Source.Csv);
            if(picker.ShowDialog(dialog)==DialogResult.OK)target.Text=string.Join("|",picker.FileNames);
        }
        form.Controls.Add(stationary,0,1);
        form.Controls.Add(UiComponents.Button("选择静态…",(_,_)=>Pick(stationary,false)),1,1);
        form.Controls.Add(flight,0,2);
        form.Controls.Add(UiComponents.Button("选择实飞…",(_,_)=>Pick(flight,true)),1,2);
        Note(hint,3);
        var times=new TableLayoutPanel { ColumnCount=2,RowCount=2,AutoSize=true,Dock=DockStyle.Top };
        times.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        times.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        times.Controls.Add(new Label{Text="开始 UTC（含）",AutoSize=true},0,0);
        times.Controls.Add(new Label{Text="结束 UTC（不含）",AutoSize=true},1,0);
        times.Controls.Add(start,0,1);
        times.Controls.Add(end,1,1);
        form.Controls.Add(times,0,4);
        form.SetColumnSpan(times,2);
        var crossDay=new CheckBox {Name="period.crossDay",Text="同时对比实飞模板（逐日留出，至少两个 UTC 日锁相）",AutoSize=true};
        form.Controls.Add(crossDay,0,5);
        form.SetColumnSpan(crossDay,2);
        Note(footer,6);
        DialogActions(dialog,ScrollDialog(form,intro,hint,footer),"生成对照");
        while(dialog.ShowDialog(this)==DialogResult.OK)
        {
            var files=flight.Text.Split('|',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            string source=stationary.Text.Trim();
            bool Parse(TextBox field,out DateTime time)=>DateTime.TryParseExact(field.Text.Trim(),"yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out time);
            if(!Parse(start,out var from) || !Parse(end,out var to) || (to-from).TotalSeconds <128 ||
                (to-from).TotalSeconds%32!=0 || !File.Exists(source) || files.Length==0 || files.Any(f=>!File.Exists(f)))
            {
                MessageBox.Show(this,"请核对原件路径和静态 UTC 起止，时长至少 128 秒且为 32 秒的整数倍。","十点周期对照");
                continue;
            }
            bool compare=crossDay.Checked;
            PeriodReviewResult? report=null;
            bool ok=await Work("核对原始记录及十点相位…",async (_,token)=>
                report=await Task.Run(()=>session.ReviewTenPoint(source,from,to,files,token,compare),token));
            if(!ok || IsDisposed || report==null || session!=_session)return;
            string Number(double? x)=>x?.ToString("F6",CultureInfo.InvariantCulture)??"无有效窗口";
            string extra=report.CrossDay switch
            {
                null=>"",
                {FlightNt:null}=>"实飞对照不可用，请检查锁相日期是否足够、模板是否有效。\n",
                var result=>$"实飞候选 {Number(result.FlightNt)}（逐日留出 {result.Templates.Length} 天，沿用静态锁相）\n"
            };
            Details("十点周期对照 · 只读",$"原始记录唯一匹配 {report.Matched:N0} / {report.Total:N0}，锁相 {report.LockedBlocks:N0} 块，跳过 {report.SkippedPoints:N0} 点。\n"+
                $"相同锁相窗口的原始总场四阶差分参考值（nT）\n原始 {Number(report.BeforeNt)}　静态候选 {Number(report.CandidateNt)}\n"+extra+
                "未筛高梯度点，不能据此评级或认定干扰成因。未改动处理值。\n\n逐点增量见 points.csv，分块判断见 blocks.csv，来源与模板见 review.json。\n"+report.Directory);
            return;
        }
    }
}
