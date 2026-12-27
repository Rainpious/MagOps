using System.Globalization;
using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingScopeDialog
{
    private Button? trace;
    private readonly ComboBox condition=Combo("tripletFilter","三线筛选条件");
    private readonly TextBox sourceLine=new() { Name="processing.tripletRow",AccessibleName="中线数据行",
        PlaceholderText="中线数据行",Enabled=false,Anchor=AnchorStyles.Left };
    private readonly DataGridView comparisons=Table("tripletRows","实际三线横断面对照");
    private readonly TextBox description=new()
    {
        Name="processing.tripletDetail", AccessibleName="支撑原行与插值详情",
        Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical
    };
    private int[] matches=[];
    private ProcessingTripletSeries? evidence;
    private bool runningTriplets;
    private string selectionText="点「复算对照」核对原批次。候选包括留出和后续未入选的记录。";

    private Control TripletPanel(ProcessingSession session, ProcessingRun run, string stepId)
    {
        var page=new TableLayoutPanel { Dock=DockStyle.Fill,RowCount=3,ColumnCount=1,Margin=Padding.Empty };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent,61));
        page.RowStyles.Add(new RowStyle(SizeType.Percent,39));
        var actions=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Margin=Padding.Empty };
        trace=UiComponents.Button("复算对照",async (_,_)=>await Replay());
        trace.Name="processing.tripletRun";
        trace.Enabled=false;
        condition.Items.AddRange(["全部三线候选","至少一侧大于限值（双侧可核）","两侧均大于限值","高程不全",
            "跨源测日","测日不全","含本步留出","中线本步改值","跨日且中线改值","侧差大且中线改值（双侧可核）"]);
        condition.SelectedIndex=0;
        actions.Controls.AddRange([trace,condition,sourceLine]);
        page.Controls.Add(actions,0,0);
        page.Controls.Add(comparisons,0,1);
        page.Controls.Add(description,0,2);
        description.Text="按本步实际输入和保存的参数，重现初次通过比较条件的横断面。核对封存结果后才显示。"+
            "候选不能直接当作拟合点。中线数据行从 1 起算，不含表头。";
        page.Resize+=(_,_) =>
        {
            condition.Width=Math.Clamp(page.ClientSize.Width-LogicalToDeviceUnits(246),LogicalToDeviceUnits(160),LogicalToDeviceUnits(294));
            sourceLine.Width=LogicalToDeviceUnits(111);
        };
        foreach (var (title,units) in new (string,int)[]{("中线行",76),("中线",72),("左线",71),("右线",71),
            ("左高差 m",93),("右高差 m",93),("插值高差 m",110),("日期",68),("本步留出",85),
            ("中线改正 nT",118),("残差 nT",108),("左支撑行",132),("右支撑行",132)})
        {
            int w=LogicalToDeviceUnits(units);
            bool pin=comparisons.Columns.Count<2;
            comparisons.Columns.Add(new DataGridViewTextBoxColumn { Name=title,HeaderText=title,
                Width=w,MinimumWidth=w,FillWeight=units,Frozen=pin,SortMode=DataGridViewColumnSortMode.NotSortable,
                AutoSizeMode=pin?DataGridViewAutoSizeColumnMode.None:DataGridViewAutoSizeColumnMode.Fill });
        }
        condition.SelectedIndexChanged+=(_,_)=>FilterTriplets();
        sourceLine.TextChanged+=(_,_)=>FilterTriplets();
        comparisons.CellValueNeeded+=DisplayPair;
        comparisons.CurrentCellChanged+=(_,_)=>DescribePair();
        return page;

        async Task Replay()
        {
            if (runningTriplets || review is not { } shown || trace is not { } button)return;
            var token=lifetime.Token;
            button.Enabled=false;
            runningTriplets=true;
            comparisons.RowCount=0;
            evidence=null;
            matches=[];
            sourceLine.Enabled=condition.Enabled=false;
            description.Text="正在复核原始输入、步骤依赖、实际点值和标记。关闭窗口可取消。";
            selectionText="正在按原参数复算…";
            Explain();
            try
            {
                var actual=await Task.Run(()=>session.OpenTripletReview(run,stepId,token),token);
                if(token.IsCancellationRequested || IsDisposed)return;
                if(actual.SourceHash!=shown.SourceHash || actual.StepKey!=shown.StepKey ||
                    actual.ProjectionKey!=shown.ProjectionKey || actual.Totals!=shown.Totals || actual.Rows.Count!=shown.Rows.Count)
                    throw new InvalidDataException("测点批次已经变化，关闭并重新选择步骤。");
                evidence=actual.Triplets??throw new InvalidDataException("无法读取三线原始对照。");
                sourceLine.Enabled=condition.Enabled=true;
                FilterTriplets();
            }
            catch(Exception ex)
            {
                if(token.IsCancellationRequested || IsDisposed)return;
                selectionText="三线复核失败。请检查输入或重新执行至当前步骤。";
                description.Text=ex.Message;
                Explain();
            }
            finally
            {
                runningTriplets=false;
                if(!token.IsCancellationRequested && !IsDisposed)button.Enabled=true;
            }
        }
    }

    private void FilterTriplets()
    {
        if(evidence is not { } series || review is not { } info)return;
        comparisons.RowCount=0;
        matches=[];
        string row=sourceLine.Text.Trim();
        long wanted=0;
        if(row.Length>0 && (!long.TryParse(row,NumberStyles.None,CultureInfo.InvariantCulture,out wanted) || wanted<1))
        {
            selectionText=description.Text="请输入从 1 起算的中线数据行号，或清空查看全部。";
            Explain();
            return;
        }
        int filterId=condition.SelectedIndex;
        bool Include(CleaningTriplet t)
        {
            var p=info.Rows[t.MiddleIndex];
            if(wanted!=0 && p.SourceRow!=wanted)return false;
            bool known=t.LeftHeightDeltaM.HasValue && t.RightHeightDeltaM.HasValue;
            bool left=known && Math.Abs(t.LeftHeightDeltaM!.Value)>series.HeightLimitM;
            bool right=known && Math.Abs(t.RightHeightDeltaM!.Value)>series.HeightLimitM;
            return filterId switch
            {
                1=>left||right,2=>left&&right,3=>!known,4=>t.CrossDay==true,5=>t.CrossDay==null,
                6=>t.Held,7=>p.Changed,8=>p.Changed&&t.CrossDay==true,9=>(left||right)&&p.Changed,_=>true
            };
        }
        matches=Enumerable.Range(0,series.Comparisons.Count).Where(i=>Include(series.Comparisons[i])).ToArray();
        selectionText=$"已核 {matches.Length:N0} / {series.Comparisons.Count:N0} 个对照。"+
            (series.HasArchivedSummary?"已匹配封存统计。":"旧版未记录分侧统计。")+"候选不代表参与拟合。";
        comparisons.RowCount=matches.Length;
        if(matches.Length==0)description.Text=series.Comparisons.Count==0?"本步无有效三线横断面对照。":"没有符合当前条件和中线数据行的对照。";
        else DescribePair();
        Explain();
    }

    private void DisplayPair(object? sender, DataGridViewCellValueEventArgs e)
    {
        if(review==null || evidence==null || e.RowIndex<0 || e.RowIndex>=matches.Length)return;
        var t=evidence.Comparisons[matches[e.RowIndex]];
        var data=review.Rows;
        var m=data[t.MiddleIndex];
        string Rows(CleaningTripletSide s)=>s.A==s.B?data[s.A].SourceRow.ToString():$"{data[s.A].SourceRow}/{data[s.B].SourceRow}";
        string Number(double? n)=>n?.ToString("G7",CultureInfo.InvariantCulture)??"—";
        e.Value=e.ColumnIndex switch
        {
            0=>m.SourceRow,1=>m.Line,2=>data[t.Left.A].Line,3=>data[t.Right.A].Line,
            4=>Number(t.LeftHeightDeltaM),5=>Number(t.RightHeightDeltaM),6=>Number(t.InterpolatedHeightDeltaM),
            7=>t.CrossDay switch { true=>"跨日",false=>"同日",_=>"待核" },
            8=>t.Held?"是":"—",9=>Number(m.CorrectionNt),10=>Number(t.ResidualNt),11=>Rows(t.Left),12=>Rows(t.Right),_=>null
        };
    }

    private void DescribePair()
    {
        if(review==null || evidence==null || comparisons.CurrentCell is not { } cell ||
            cell.RowIndex<0 || cell.RowIndex>=matches.Length)return;
        var t=evidence.Comparisons[matches[cell.RowIndex]];
        var data=review.Rows;
        var p=data[t.MiddleIndex];
        static string N(double? value)=>value?.ToString("G12",CultureInfo.InvariantCulture)??"—";
        static string Day(string? d)=>string.IsNullOrWhiteSpace(d)?"测日待核":d;
        static string Tag(int sign,bool held)=> (sign>0?"正向":"反向")+(held?"  留出":"");
        string Side(string name,CleaningTripletSide s,double? dz)
        {
            var a=data[s.A];
            var b=data[s.B];
            string support=s.A==s.B?$"命中数据行 {a.SourceRow}":$"支撑行 {a.SourceRow}/{b.SourceRow}   后者权重 {N(s.WeightB)}";
            return $"{name}  {a.Line}  段 {a.SegmentId}   {Tag(s.Sign,s.Held)}   {Day(s.Day)}   {support}   横距 {N(s.DistanceM)} m   高程 {N(s.HeightM)} m   高差 {N(dz)} m   磁场 {N(s.FieldNt)} nT";
        }
        description.Text=string.Join(Environment.NewLine,
            $"中线  {p.Line}  段 {p.SegmentId}   数据行 {p.SourceRow}   {Tag(t.MiddleSign,t.MiddleHeld)}   {Day(t.MiddleDay)}   高程 {N(t.MiddleHeightM)} m   输入 {N(t.MiddleFieldNt)} nT   实际改正 {N(p.CorrectionNt)} nT",
            Side("左侧",t.Left,t.LeftHeightDeltaM),Side("右侧",t.Right,t.RightHeightDeltaM),
            $"横向插值高程 {N(t.InterpolatedHeightM)} m   插值高差 {N(t.InterpolatedHeightDeltaM)} m   高差限值 {N(evidence.HeightLimitM)} m   高程右权 {N(t.RightHeightWeight)}",
            $"背景 {N(t.BackgroundNt)} nT   中线减背景 {N(t.ResidualNt)} nT   方法使用的差 {N(t.SignedDifferenceNt)} nT   磁场右权 {N(t.RightFieldWeight)}",
            $"左右按格网北顺时针 {N(evidence.Azimuth)}° 的正向。高差为侧线或插值高程减中线。日期按源表，无时区换算。行号扣除表头。");
    }
}
