using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace MagOps.Reporting;

public partial record StaticBatch
{
    // The small summary sheets were already written by earlier versions. Compare them
    // directly, leaving large observation sheets unopened and historical files unchanged.
    private void CheckWorkbook(string manifest)
    {
        string path = Path.Combine(Path.GetDirectoryName(manifest)!, "静态试验.xlsx");
        if (!Files.ContainsKey("静态试验.xlsx"))
        {
            if (File.Exists(path)) throw new InvalidDataException("试验清单未记录现有工作簿，请重新核对。");
            return;
        }
        try
        {
            using var book = SpreadsheetDocument.Open(path,false);
            var part = book.WorkbookPart ?? throw new InvalidDataException("静态试验工作簿内容不完整。");
            var sheets = part.Workbook?.Sheets?.Elements<Sheet>().ToArray() ?? [];
            InvalidDataException Conflict(string section) => new($"静态试验清单与工作簿的“{section}”不一致，请重新核对该批次。");
            bool Has(string section) => sheets.Any(s=>s.Name?.Value==section);
            string[][] Table(string section)
            {
                var found = sheets.Where(s=>s.Name?.Value==section).ToArray();
                if(found.Length!=1 || found[0].Id?.Value is not string id ||
                    part.GetPartById(id) is not WorksheetPart sheet ||
                    sheet.Worksheet?.GetFirstChild<SheetData>() is not {} data) throw Conflict(section);
                return data.Elements<Row>().Select(r=>r.Elements<Cell>()
                    .Select(c=>c.CellValue?.Text ?? "").ToArray()).ToArray();
            }
            static string Format(object? value) => value is DateTimeOffset t ? t.UtcDateTime.ToString("O") :
                Convert.ToString(value,CultureInfo.InvariantCulture) ?? "";
            void Check(string title,string[][] rows,int index,params object?[] values)
            {
                if (index>=rows.Length || rows[index].Length < values.Length ||
                    !values.Select(Format).SequenceEqual(rows[index].Take(values.Length))) throw Conflict(title);
            }
            if (Has("人工排除") != (Review!=null)) throw Conflict("人工排除");
            if (Review is {} log)
            {
                if (log.Intervals.Any(x=>x?.Interval==null)) throw Conflict("人工排除");
                TrialReview.Validate(log.Intervals.Select(x=>x.Interval).ToArray(), Start, End);
                var evidence = Table("人工排除");
                int n=1;
                foreach (var item in log.Intervals)
                    Check("人工排除",evidence,n++,item.Interval.StartUtc,item.Interval.EndUtc,item.Interval.Reason,item.Primary,item.Ground);
                if (evidence.Length!=n+4) throw Conflict("人工排除");
                Check("人工排除",evidence,n+2,"排除前",log.BeforeMatches,log.BeforeWindows,log.BeforeNoise,
                    log.BeforePair?.Nearest?.Range,log.BeforePair?.Centered?.Range);
                Check("人工排除",evidence,n+3,"排除后",Matches,Windows,Noise,Comparison?.Nearest?.Range,Comparison?.Centered?.Range);
            }
            if (Has("试验信息") || Review!=null)
            {
                var info = Table("试验信息");
                Check("试验信息",info,0,"试验名称",Name,Kind);
                Check("试验信息",info,1,"运行条件",Conditions);
                Check("试验信息",info,2,"UTC 起止",Start,End);
                Check("试验信息",info,3,"目标间隔 s",Step/1e7);
                int source = Array.FindIndex(info,r=>r.FirstOrDefault()=="来源");
                if (source < 0) throw Conflict("试验信息");
                Check("试验信息",info,source,"来源",Source,Hash,Offset);
                if (Kind=="PAIR") Check("试验信息",info,source+1,"地面来源",Base,BaseHash,BaseOffset);
                int algorithm = Array.FindIndex(info,r=>r.FirstOrDefault()=="算法");
                if (algorithm<0 || info[algorithm].Length<2 ||
                    (ClockMethod!=null && ClockMethod!=info[algorithm][1]) ||
                    (ClockMethod==null && info.Any(r=>r.FirstOrDefault()=="时标口径")) ||
                    (Comparison is {} stats && stats.Fitted!=(info[algorithm][1]==TrialSource.FittedClock)))
                    throw Conflict("试验信息");
                Check("统计结果",Table("统计结果"),1,Name,Matches,Windows,Noise,Range);
            }
            if (Has("一致性统计") != (Comparison!=null)) throw Conflict("一致性统计");
            if (Comparison is {} pair)
            {
                if (Kind!="PAIR" || pair.Nearest==null || pair.Centered==null) throw Conflict("一致性统计");
                var comparison = Table("一致性统计");
                void Method(int index,string label,PairStats s) =>
                    Check("一致性统计",comparison,index,label,s.Count,s.Mean,s.Sd,s.Range,s.Alerts);
                Method(1,"最近原始点",pair.Nearest);
                Method(2,"前后各 0.5 s",pair.Centered);
                Check("一致性统计",comparison,3,"日期补偿 d",pair.Days,"时间补偿 s",pair.Seconds);
            }
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or System.Xml.XmlException or ArgumentException or KeyNotFoundException)
        {
            throw new InvalidDataException("静态试验工作簿无法核对，请检查该批次。",ex);
        }
    }
}
