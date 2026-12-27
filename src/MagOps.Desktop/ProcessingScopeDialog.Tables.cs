using System.Globalization;
using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingScopeDialog
{
    private static DataGridView Table(string name,string title)=>new()
    {
        Name="processing."+name,AccessibleName=title,ReadOnly=true,VirtualMode=true,Dock=DockStyle.Fill,
        AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoGenerateColumns=false,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect,
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
    };

    private void SetupTables()
    {
        void Columns(DataGridView table,params (string Title,int Width)[] list)
        {
            foreach(var (title,width) in list)
            {
                bool pinned=table.Columns.Count<(table==lines?1:2);
                int scaled=LogicalToDeviceUnits(width);
                table.Columns.Add(new DataGridViewTextBoxColumn { Name=title,HeaderText=title,MinimumWidth=scaled,
                    AutoSizeMode=pinned?DataGridViewAutoSizeColumnMode.None:DataGridViewAutoSizeColumnMode.Fill,
                    Frozen=pinned,Width=scaled,FillWeight=width, SortMode=DataGridViewColumnSortMode.NotSortable });
            }
        }
        Columns(lines,("线号",78),("段数",56));
        Columns(legs,("段号",57),("线号",78),("数据行",114));
        foreach(var list in new[]{lines,legs})
        {
            bool byLine=list==lines;
            Columns(list,("测点",71),("本步留出",83),("仅历史留出",96),("仅历史且改值",110),("保护",70),
                ("保护且改值",98),("本步改值",86),("本步留出且改值",128),("本步留出且标有 Estimated",144),
                ("当前掩膜",83),("本步屏蔽",85),("累计留出",90));
            list.CellValueNeeded+=(_,e)=>
            {
                if(review is not {} data || e.RowIndex<0)return;
                if(byLine && e.RowIndex<data.Lines.Count)
                {
                    var line=data.Lines[e.RowIndex];
                    e.Value=e.ColumnIndex switch {0=>line.Line,1=>line.SegmentCount,
                        _=>CountCell(line.Counts,e.ColumnIndex-2,data.Comparable)};
                }
                if(!byLine && e.RowIndex<data.Segments.Count)
                {
                    var leg=data.Segments[e.RowIndex];
                    e.Value=e.ColumnIndex switch {0=>leg.SegmentId,1=>leg.Line,2=>$"{leg.FirstRow}–{leg.LastRow}",
                        _=>CountCell(leg.Counts,e.ColumnIndex-3,data.Comparable)};
                }
            };
            void Open(int row)
            {
                if(review==null || row<0 || row>=list.RowCount)return;
                group.SelectedIndex=1+row+(byLine?0:review.Lines.Count);
                filter.SelectedIndex=0;
                pages.SelectedIndex=2;
            }
            list.CellDoubleClick+=(_,e)=>Open(e.RowIndex);
            list.KeyDown+=(_,e)=>
            {
                if(e.KeyCode==Keys.Enter && list.CurrentRow!=null)
                {
                    e.SuppressKeyPress=true;
                    Open(list.CurrentRow.Index);
                }
            };
        }
        Columns(points,("记录号",71),("数据行",78),("线号",80),("段号",58),("留出范围",94),("保护",57),
            ("掩膜",57),("前值 nT",118),("本步值 nT",118),("本步改正 nT",120),("本步标记",221),("累计标记",243));
        points.CellToolTipTextNeeded+=(_,e)=>
        {
            if(review==null || e.RowIndex<0 || e.RowIndex>=selected.Length || e.ColumnIndex<7)return;
            var r=review.Rows[selected[e.RowIndex]];
            if(e.ColumnIndex>=10)
            {
                e.ToolTipText=(e.ColumnIndex==10?r.StepFlags:r.ProcessingFlags).ToString();
                return;
            }
            double? v=e.ColumnIndex switch { 7=>r.BeforeNt,8=>r.AfterNt,_=>r.CorrectionNt };
            e.ToolTipText=v.HasValue?v.Value.ToString("R",CultureInfo.InvariantCulture)+" nT":"不可比或无有效值";
        };
        points.CellValueNeeded+=(_,e)=>
        {
            if(review==null || e.RowIndex<0 || e.RowIndex>=selected.Length)return;
            var r=review.Rows[selected[e.RowIndex]];
            static string Number(double? v)=>v?.ToString("G9",CultureInfo.InvariantCulture)??"—";
            static string Flags(CleaningFlags bits)=>bits==CleaningFlags.None?"—":bits.ToString();
            e.Value=e.ColumnIndex switch
            {
                0=>r.RecordId,1=>r.SourceRow,2=>r.Line,3=>r.SegmentId,
                4=>r.StepHeld?"本步":r.HistoryOnly?"仅历史":"—",5=>r.Protected?"是":"—",6=>r.Masked?"是":"—",
                7=>Number(r.BeforeNt),8=>Number(r.AfterNt),9=>Number(r.CorrectionNt),
                10=>Flags(r.StepFlags),11=>Flags(r.ProcessingFlags),_=>null
            };
        };
    }

    private static object? CountCell(ProcessingScopeCounts n,int col,bool comparable)
    {
        if(!comparable && col is 3 or 5 or 6 or 7)return "—";
        return col switch
        {
            0=>n.Total,1=>n.StepHeld,2=>n.HistoryOnly,3=>n.HistoryChanged,4=>n.Protected,5=>n.ProtectedChanged,
            6=>n.Changed,7=>n.StepHeldChanged,8=>n.HeldEstimated,9=>n.Masked,10=>n.StepMasked,11=>n.Held,_=>null
        };
    }

    private void SelectPoints()
    {
        if(review==null || group.SelectedItem is not Group g)return;
        int key=filter.SelectedIndex;
        bool Include(ProcessingScopeRow r)
        {
            if(g.Segment.HasValue && r.SegmentId!=g.Segment)return false;
            if(g.Line!=null && !string.Equals(g.Line,r.Line,StringComparison.OrdinalIgnoreCase))return false;
            return key switch
            {
                1=>r.StepHeld,2=>r.StepHeld && r.Changed,3=>r.HistoryOnly,4=>r.HistoryChanged,5=>r.HeldEstimated,
                6=>r.Protected,7=>r.Protected && r.Changed,8=>r.Changed,9=>r.Masked,10=>r.StepMasked,_=>true
            };
        }
        points.RowCount=0;
        selected=Enumerable.Range(0,review.Rows.Count).Where(i=>Include(review.Rows[i])).ToArray();
        points.RowCount=selected.Length;
        Explain();
        if(!review.Comparable && key is 2 or 4 or 7 or 8)
            status.Text="本步没有同一物理量的前值，不能按改值筛选。";
    }
}
