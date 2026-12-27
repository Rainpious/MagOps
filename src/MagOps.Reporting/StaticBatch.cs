using System.Globalization;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace MagOps.Reporting;

public partial record StaticBatch(string Kind,string Name,string Conditions,DateTimeOffset Start,DateTimeOffset End,long Step,
    string Source,string Hash,int Offset,string? Base,string? BaseHash,int BaseOffset,double? Noise,double? Range,
    int Windows,int Matches,Dictionary<string,string> Files)
{
    public TrialReview? Review {get;init;}
    public PairSummary? Comparison {get;init;}
    public string? ClockMethod {get;init;}
    public TrialPeak[] Peaks {get;init;}=[];
    public static string Folder(string root,string area) => Path.Combine(ReportInputStore.DirectoryFor(root,area),"静态试验");
    // Metadata only. Opening or adopting a result still verifies its files.
    public static IReadOnlyList<(string Path,StaticBatch? Batch)> History(string? directory)
    {
        var items = new List<(string,StaticBatch?)>();
        if (string.IsNullOrEmpty(directory)) return items;
        string[] folders;
        try { folders = Directory.GetDirectories(directory); }
        catch (DirectoryNotFoundException) { return items; }
        foreach (string subdir in folders.OrderDescending())
        {
            string file = Path.Combine(subdir,"静态试验.json");
            if (!File.Exists(file)) continue;
            try
            {
                var b = Open(file,false);
                items.Add((file,b.Kind is "AIR" or "GROUND" or "PAIR" && !string.IsNullOrWhiteSpace(b.Name) &&
                    b.Start != default && b.End >= b.Start && b.Files != null ? b : null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                items.Add((file,null));
            }
        }
        return items;
    }

    public static StaticBatch Open(string path,bool verify=true)
    {
        var b=JsonSerializer.Deserialize<StaticBatch>(File.ReadAllText(path)) ?? throw new InvalidDataException();
        if(verify)
        {
            if(b.Files==null) throw new InvalidDataException("静态试验缺少成果文件清单。");
            if(b.Review==null && (b.Files.ContainsKey("验算序列.csv") || b.Files.ContainsKey("地面验算序列.csv")))
                throw new InvalidDataException("验算序列缺少人工排除说明。");
            if(b.Review!=null && (b.Review.Intervals is not {Length:>0} || !b.Files.ContainsKey("验算序列.csv") ||
                b.Kind=="PAIR" && !b.Files.ContainsKey("地面验算序列.csv") || !b.Files.ContainsKey("静态试验.xlsx")))
                throw new InvalidDataException("人工排除记录缺少验算序列或试验工作簿。");
            if(!b.Files.ContainsKey("原始序列.csv") || b.Files.Any(f=>Path.GetFileName(f.Key)!=f.Key ||
                ReportSnapshotBuilder.Hash(Path.Combine(Path.GetDirectoryName(path)!,f.Key))!=f.Value))
                throw new InvalidDataException("试验成果已变化，请重新验算。");
            b.CheckWorkbook(path);
            if(File.Exists(b.Source) && ReportSnapshotBuilder.Hash(b.Source)!=b.Hash ||
                b.Base!=null && File.Exists(b.Base) && ReportSnapshotBuilder.Hash(b.Base)!=b.BaseHash)
                throw new InvalidDataException("原始观测文件已变化，请复核。");
        }
        return b;
    }
    public ReportStaticTrial Trial(string manifest)
    {
        if(Kind is not ("AIR" or "GROUND") || Noise==null || string.IsNullOrWhiteSpace(Conditions))
            throw new InvalidDataException("须有有效噪声统计和设备运行条件。");
        return new(){Kind=Kind,Name=Name,Confirmed=true,Conditions=(ClockMethod==null?Conditions:Conditions+" · "+ClockMethod+" · 参考统计")+(Review==null?"":" · "+Review.Description),SampleIntervalSeconds=Step/1e7,
            StartUtc=Start.UtcDateTime.ToString("O"),EndUtc=End.UtcDateTime.ToString("O"),
            CsvPath=Path.Combine(Path.GetDirectoryName(manifest)!,Review==null?"原始序列.csv":"验算序列.csv")};
    }
    public static string Save(string parent,string kind,string name,string conditions,DateTimeOffset start,DateTimeOffset end,
        long step,TrialSource a,TrialSource? b,StaticSurvey run,byte[] plot,byte[] detail)
    {
        if(a.Rows.Length+(long)(b?.Rows.Length??0)>1048575)
            throw new InvalidDataException("超过单张 Excel 数据行上限，请按独立试验拆分文件。");
        if(ReportSnapshotBuilder.Hash(a.Path)!=a.Hash || b!=null && ReportSnapshotBuilder.Hash(b.Path)!=b.Hash)
            throw new InvalidDataException("来源变化，请重新导入。");
        string dir=Path.Combine(parent,$"{DateTime.Now:yyyyMMdd_HHmmss}_{kind}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string FileAt(string file)=>Path.Combine(dir,file);
        var batch=new StaticBatch(kind,name,conditions,start,end,step,a.Path,a.Hash,a.Offset,b?.Path,b?.Hash,b?.Offset??0,
            run.Noise,run.Range,run.Windows.Length,run.Picks.Count(x=>x.Value!=null),new()){Review=run.Review,Comparison=run.Comparison,ClockMethod=a.Recovered?a.Clock:null,Peaks=run.Peaks};
        void Raw(TrialSource source,string file)
        {
            using var w=new StreamWriter(FileAt(file),false,Encoding.UTF8);
            w.WriteLine("DateUtc,TimeUtc,RawMagNt,Line,Record,Segment,"+(source.Recovered?"Optical128V1,EstimatedUtc":"MagOpsStaticV1")+(b!=null?",RawStamp,SQ":""));
            foreach(var r in source.Rows)
                w.WriteLine((r.Time==DateTimeOffset.MinValue?",":r.Time.ToString("yyyy-MM-dd,HH:mm:ss.fffffff",CultureInfo.InvariantCulture))+FormattableString.Invariant($",{r.Mag:R},{r.Line},{r.Record},\"{r.Segment.Replace("\"","\"\"")}\",1")+(source.Recovered?","+r.Estimate?.UtcDateTime.ToString("O"):"")+(b!=null?FormattableString.Invariant($",{r.RawStamp},{r.Sq}"):""));
        }
        Raw(a,"原始序列.csv");
        if(run.Review is {} review)
        {
            var intervals=review.Intervals.Select(x=>x.Interval).ToArray();
            Raw(TrialReview.Apply(a,intervals),"验算序列.csv");
            if(b!=null && run.Comparison is {} c)
                Raw(TrialReview.Apply(b,intervals,c.Days,c.Seconds),"地面验算序列.csv");
        }
        if(b!=null) Raw(b,"地面序列.csv");
        File.WriteAllBytes(FileAt(b==null?"原始磁场.png":"一致性.png"),plot);
        File.WriteAllBytes(FileAt(b==null?"四阶差分.png":"差值变化.png"),detail);
        using(var book=SpreadsheetDocument.Create(FileAt("静态试验.xlsx"),SpreadsheetDocumentType.Workbook))
        {
            var part=book.AddWorkbookPart();
            var sheets=new Sheets();
            part.Workbook=new Workbook(sheets);
            void SheetTable(string title,Action<Action<object?[]>> fill)
            {
                var sheet=part.AddNewPart<WorksheetPart>();
                using var writer=OpenXmlWriter.Create(sheet);
                writer.WriteStartElement(new Worksheet());
                writer.WriteStartElement(new Columns());
                writer.WriteElement(new Column{Min=1,Max=18,Width=27,CustomWidth=true});
                writer.WriteEndElement();
                writer.WriteStartElement(new SheetData());
                fill(cells=>{
                    writer.WriteStartElement(new Row());
                    foreach(var cell in cells)
                    {
                        bool number=cell is int or double or long;
                        string text=cell is DateTimeOffset t?t.UtcDateTime.ToString("O"):Convert.ToString(cell,CultureInfo.InvariantCulture)??"";
                        writer.WriteElement(new Cell{DataType=number?CellValues.Number:CellValues.String,CellValue=new CellValue(text)});
                    }
                    writer.WriteEndElement();
                });
                writer.WriteEndElement();writer.WriteEndElement();
                sheets.Append(new Sheet{Id=part.GetIdOfPart(sheet),Name=title,SheetId=(uint)sheets.ChildElements.Count+1});
            }
            SheetTable("试验信息",add=>{
                add(["试验名称",name,kind]);add(["运行条件",conditions]);add(["UTC 起止",start,end]);add(["目标间隔 s",step/1e7]);
                if(a.Recovered)add(["时标口径",b==null?"原生序列 · 未恢复区间断窗":"地面时刻最近点 ≤68 ms，等距取早","仅供复核"]);
                add(["来源",a.Path,a.Hash,a.Offset]);if(b!=null)add(["地面来源",b.Path,b.Hash,b.Offset]);
                add(["算法",a.Clock,b==null?"SD(D4/16) 样本标准差":"光泵减地面站"]);
            });
            if(run.Review is {} log)
                SheetTable("人工排除",add=>{
                    add(["起始 UTC（含）","截止 UTC（含）","原因","主序列有效点","配对地面有效点"]);
                    foreach(var row in log.Intervals)add([row.Interval.StartUtc,row.Interval.EndUtc,row.Interval.Reason,row.Primary,row.Ground]);
                    add(["校时后主序列及配对地面按相同时段置空，原始序列保留。"]);
                    add(["阶段","有效抽点","四阶窗口","Sn nT","最近点极差 nT","1 s 居中极差 nT"]);
                    add(["排除前",log.BeforeMatches,log.BeforeWindows,log.BeforeNoise,log.BeforePair?.Nearest.Range,log.BeforePair?.Centered.Range]);
                    add(["排除后",batch.Matches,batch.Windows,batch.Noise,run.Comparison?.Nearest.Range,run.Comparison?.Centered.Range]);
                });
            if(run.Review is {} trace)
            {
                void Trace(string title,TrialSource src,int days,int seconds)=>SheetTable(title,add=>{
                    add(["原始行","记录号","源 UTC","验算 UTC","原磁场 nT","排除原因"]);
                    foreach(var r in src.Rows)
                    {
                        if(r.Mag==null || r.Coarse && r.Estimate==null)continue;
                        var time=r.Effective.AddDays(days).AddSeconds(seconds);
                        var entry=trace.Intervals.FirstOrDefault(x=>x.Interval.Includes(time));
                        if(entry!=null)add([r.Line,r.Record,r.Time,time,r.Mag,entry.Interval.Reason]);
                    }
                });
                Trace("主序列排除明细",a,0,0);
                if(b!=null && run.Comparison is {} shift)Trace("地面排除明细",b,shift.Days,shift.Seconds);
            }
            SheetTable("统计结果",add=>{
                add(["仅供复核","有效点","窗口","Sn (nT)","差值极差 (nT)","原始中断数","目标点数"]);
                add([name,batch.Matches,batch.Windows,batch.Noise,batch.Range,run.Breaks,run.TargetCount??(end-start).Ticks/step+1]);
            });
            if(run.Comparison is {} pair){
                SheetTable("一致性统计",add=>{
                    add(["方法","有效","平均差 nT","样本标准差 nT","极差 nT","局部偏离","地面记录"]);
                    void RowOf(string label,PairStats z)=>add([label,z.Count,z.Mean,z.Sd,z.Range,z.Alerts,run.TargetCount]);
                    RowOf("最近原始点",pair.Nearest);RowOf("前后各 0.5 s",pair.Centered);
                    add(["日期补偿 d",pair.Days,"时间补偿 s",pair.Seconds,a.Clock]);
                    add(["局部偏离","前后各 30 s 中位数偏离 >0.3 nT","仅供复核，未删除"]);
                });
                SheetTable("一致性明细",add=>{
                    add(["原始19T UTC","校正UTC","地面行","SQ","地面 nT","光泵行","光泵 UTC","光泵 nT","时差 ms","最近点差 nT","窗口首行","末行","点数","1 s 平均差 nT","提示"]);
                    foreach(var d in run.Details){
                        var t=d.Station.Time.AddDays(pair.Days).AddSeconds(pair.Seconds);
                        add([d.Station.Time,t,d.Station.Line,d.Station.Sq,d.Station.Mag,d.Air?.Line,d.Air?.Effective,d.Air?.Mag,
                            (d.Air?.Effective-t)?.TotalMilliseconds,d.Delta,d.First,d.Last,d.Count,d.AverageDelta,d.Reason]);
                    }
                });
            }
            SheetTable("原始数据",add=>{
                add(["文件","原始行","记录号","UTC","磁场 nT","采集段","推算 UTC","原始时标文本","SQ"]);
                foreach(var src in b==null?new[]{a}:new[]{a,b})
                    foreach(var r in src.Rows)add([Path.GetFileName(src.Path),r.Line,r.Record,r.Time==DateTimeOffset.MinValue?null:r.Time,r.Mag,r.Segment,r.Estimate,r.RawStamp,r.Sq]);
            });
            SheetTable("抽点明细",add=>{
                add(["格号","目标UTC","采用UTC（含推算）","原始行","记录号","磁场 nT","配对UTC","配对行","配对磁场","计算值 nT","采用间隔 s","原始UTC","时差 ms"]);
                DateTimeOffset? last=null;
                foreach(var p in run.Picks)
                {
                    add([p.Bin,p.Target,p.Row.Effective,p.Row.Line,p.Row.Record,p.Row.Mag,p.Other?.Time,p.Other?.Line,p.Other?.Mag,p.Value,(p.Row.Effective-last)?.TotalSeconds,p.Row.Time,(p.Row.Effective-p.Target).TotalMilliseconds]);
                    last=p.Row.Effective;
                }
            });
            SheetTable("四阶差分",add=>{
                add(["首格","行1","行2","行3","行4","行5","D4","D4/16","离均差平方"]);
                var mean=run.Windows.Select(w=>w.D4/16).DefaultIfEmpty().Average();
                foreach(var w in run.Windows)
                {
                    int i=w.First;var p=run.Picks;
                    add([p[i].Bin,p[i].Row.Line,p[i+1].Row.Line,p[i+2].Row.Line,p[i+3].Row.Line,p[i+4].Row.Line,w.D4,w.D4/16,Math.Pow(w.D4/16-mean,2)]);
                }
            });
            SheetTable("异常记录",add=>{
                add(["起始格","截止格","原因"]);
                long next=0;
                foreach(var p in run.Picks){
                    if(p.Bin>next)add([next,p.Bin-1,"缺少精确时标"]);
                    if(p.Value==null)add([p.Bin,p.Bin,"无效值或未匹配"]);
                    next=p.Bin+1;
                }
                long targets=run.TargetCount??(end-start).Ticks/step+1;
                if(!(a.Recovered && b==null) && next<targets)add([next,targets-1,"末段缺失"]);
                if(a.Recovered)
                {
                    for(int i=0;i<a.Rows.Length;i++)
                    {
                        var row=a.Rows[i];
                        if(!row.Estimate.HasValue)add([null,null,"未恢复 · 原始行 "+row.Line]);
                        else if(row.Mag==null || i>0 && !OpticalClock.Continuous(a.Rows[i-1],row))add([null,null,"中断或无效原始行 "+row.Line]);
                    }
                }
                else for(int i=1;i<a.Rows.Length;i++)
                    if(a.Rows[i-1].Segment!=a.Rows[i].Segment || (a.Rows[i].Time-a.Rows[i-1].Time).Ticks!=a.Step || a.Rows[i].Mag==null)
                        add([null,null,"中断或无效原始行 "+a.Rows[i].Line]);
            });
            if(run.Peaks.Length>0)SheetTable("周期检查",add=>{
                add(["160秒 Hann 窗","目标 Hz","超4倍窗","总窗","幅值中位 nT","背景倍数中位"]);
                foreach(var h in run.Peaks)add([h.Name,h.Frequency,h.Hits,h.Windows,h.MedianAmplitude,h.MedianRatio]);
                add(["仅提示复核","不扣除频率分量，不判定干扰来源"]);
            });
            part.Workbook.Save();
        }
        foreach(var file in Directory.GetFiles(dir))batch.Files.Add(Path.GetFileName(file),ReportSnapshotBuilder.Hash(file));
        var manifest=FileAt("静态试验.json");
        File.WriteAllText(manifest,JsonSerializer.Serialize(batch,new JsonSerializerOptions{WriteIndented=true}));
        return manifest;
    }
}
