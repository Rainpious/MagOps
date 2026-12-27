using MagOps.Infrastructure.Services;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using MagOps.Core.Coordinates;
using System.Globalization;
using System.Xml.Linq;

namespace MagOps.Reporting;

public static class DailyReview
{
    public static void Write(DailyReport r,string dir)
    {
        using var book=SpreadsheetDocument.Create(Path.Combine(dir,"测线与补飞复核.xlsx"),SpreadsheetDocumentType.Workbook);
        var part=book.AddWorkbookPart();
        var sheets=new Sheets();part.Workbook=new Workbook(sheets);
        void Sheet(string title,Action<Action<object[]>> fill)
        {
            var sheet=part.AddNewPart<WorksheetPart>();
            var data=new SheetData();
            sheet.Worksheet=new Worksheet(new Columns(new Column{Min=1,Max=16,Width=21,CustomWidth=true}),data);
            fill(values=>data.Append(new Row(values.Select(x=>new Cell{
                DataType=x is int or double?CellValues.Number:CellValues.String,
                CellValue=new CellValue(Convert.ToString(x,CultureInfo.InvariantCulture)??"")}))));
            sheet.Worksheet.Save();
            sheets.Append(new Sheet{Id=part.GetIdOfPart(sheet),Name=title,SheetId=(uint)sheets.ChildElements.Count+1});
        }
        Sheet("工作量",add=>{
            add(["项目工区",r.Area,"日期",r.Day.ToString("yyyy-MM-dd"),"中央经线",r.Meridian]);
            add(["基准指纹",r.Fingerprint]);add(["统计范围","按扫描目录中截至所选日的轨迹合并，供外业初查"]);
            add(["任务组","线号","设计 m","当日覆盖 m","当日新增 m","累计覆盖 m","剩余 m","状态","任务标识"]);
            foreach(var l in r.Lines)add([l.Task.SortieName,l.Name,l.Length,l.Covered(l.Today),l.Added,l.Total,
                Math.Max(0,l.Length-l.Total),l.Gaps.Count>0?"有缺口":l.Total>=l.Length-.01?"已覆盖":l.Total>0?"部分覆盖":"未覆盖",l.Task.TaskId]);
        });
        Sheet("区段复核",add=>{
            add(["任务组","线号","状态","缺口 m","起距 m","止距 m","起点经度","起点纬度","终点经度","终点纬度","里程原点","源文件","起记录号","止记录号","起时刻","止时刻"]);
            foreach(var (l,g) in r.Issues){
                var a=LL(l.At(g.Start));var b=LL(l.At(g.End));if(l.Reverse)(a,b)=(b,a);
                add([l.Task.SortieName,l.Name,g.Confirmed?"补飞":"待复核",g.Length,l.Station(g),l.Station(g)+g.Length,g.First?.Longitude??a.Longitude,g.First?.Latitude??a.Latitude,g.Last?.Longitude??b.Longitude,g.Last?.Latitude??b.Latitude,"实飞方向起端",
                    Path.GetFileName(g.First?.SourceFile??""),g.First?.SourceRecord.ToString()??"",g.Last?.SourceRecord.ToString()??"",g.From?.ToString("HH:mm:ss")??"",g.To?.ToString("HH:mm:ss")??""]);
            }
        });
        Sheet("质量提示",add=>{add([r.GroundText]);foreach(var msg in r.Notes)add([msg]);add([r.Supplement]);add([r.Next]);});
        part.Workbook.Save();
        (double Longitude,double Latitude) LL(DailyPoint p)=>CoordinateService.GaussKrugerInverse(p.X,p.Y,r.Meridian);
        string Coord(DailyPoint p){var q=LL(p);return FormattableString.Invariant($"{q.Longitude:F9},{q.Latitude:F9},0");}
        XNamespace k="http://www.opengis.net/kml/2.2";
        foreach(bool whole in new[]{false,true}){
            var root=new XElement(k+"Document",new XElement(k+"description","仅供复核定位，执行航线须另行核定。"));
            foreach(var l in r.Active.Where(l=>l.Gaps.Any(g=>g.Confirmed))){
                foreach(var g in whole?new[]{new DailyGap(0,l.Length)}:l.Gaps.Where(g=>g.Confirmed)){
                    var a=l.At(g.Start);var b=l.At(g.End);if(l.Reverse)(a,b)=(b,a);
                    root.Add(new XElement(k+"Placemark",new XElement(k+"name",l.Task.SortieName+" "+l.Name),
                        new XElement(k+"Style",new XElement(k+"LineStyle",new XElement(k+"color","ff2222cc"),new XElement(k+"width",4))),
                        new XElement(k+"LineString",new XElement(k+"coordinates",Coord(a)+" "+Coord(b)))));
                }
            }
            if(root.Elements(k+"Placemark").Any())new XDocument(new XElement(k+"kml",root)).Save(Path.Combine(dir,whole?"补飞整线.kml":"待补飞区段.kml"));
        }
    }
}