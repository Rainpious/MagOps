using System.Text;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    internal static void CheckAuditColumns(string[] header)
    {
        if (SurveyTableChannels.Find(header,"MagOpsAuditVersion") >= 0)
            throw new InvalidDataException("这是保留原始列和屏蔽行的审计表。请使用有效测点 current.csv 或从历史批次继续处理。");
    }

    // The exchange name encodes the quantity, while MagOpsField identifies the actual step.
    // Cleaning, heading and levelling can operate either side of a microlevelling step.
    internal static string ExchangeColumn(string quantity, string channel) => (quantity, channel) switch
    {
        ("站差", "RoverBaseDifferenceNt") => "rigai",
        ("调平前异常", "RmiPreLevelNt" or "RmiIgrfCorrectedNt" or "RmiCleanedNt" or
            "RmiHeadingCorrectedNt" or "RmiLevelledNt") => "dTgz",
        ("已调平异常", "RmiFinalNt" or "RmiMicrolevelledNt" or "RmiCleanedNt" or
            "RmiHeadingCorrectedNt" or "RmiLevelledNt") => "dT",
        ("日变校正总场", "TmiDiurnalCorrectedNt" or "TmiCleanedNt" or "TmiHeadingCorrectedNt") => "TmiDiurnalCorrectedNt",
        ("网格回采异常", "GridSampledRmiNt") => "GridSampledRmiNt",
        ("原始总场", "TmiRawNt" or "TmiCleanedNt") => channel,
        _ => throw new InvalidDataException($"有效测点表的通道声明无效或冲突：MagOpsField={channel}，MagOpsQuantity={quantity}。")
    };

    // One active magnetic column, original source and record identifiers, no masked rows.
    // No original dT or rigai may shadow a corrected working value on re-import.
    private void WriteCurrent(string dir,PointFrame frame,StageOutput output,CancellationToken token)
    {
        string magnetic = ExchangeColumn(frame.Quantity,output.Channel);
        int date = SurveyTableChannels.Find(Source.Columns,SurveyTableChannels.Date);
        int time = SurveyTableChannels.Find(Source.Columns,SurveyTableChannels.Time);
        int leg = SurveyTableChannels.Find(Source.Columns,"SourceLeg","FlightLegId");
        bool raw = Source.Channels.ContainsKey("RawMag");
        using var csv = new StreamWriter(Path.Combine(dir,"current.csv"),false,new UTF8Encoding(true));
        var header = new List<string>
        {
            "Line","LinePass","LineTaskId","Longitude","Latitude","X","Y",magnetic,"Inc","Dec","Tof","Altitude",
            "Signal","Senser_sta","Device","Flight","Block","SourceLeg","MagOpsRecordId","MagOpsSourceRow","MagOpsProtected",
            "MagOpsFlags","MagOpsInputHash","MagOpsStepKey","MagOpsField","MagOpsQuantity","MagOpsSegment","MagOpsSurveySegment"
        };
        int mapPass = SurveyTableChannels.Find(Source.Columns,OasisPassPlan.Column);
        if (mapPass >= 0) header.Add(OasisPassPlan.Column);
        if (raw) header.Add("RawMagNt");
        if (date >= 0) header.Add(Source.Columns[date]);
        if (time >= 0) header.Add(Source.Columns[time]);
        csv.WriteLine(string.Join(",",header.Select(Csv)));
        int exclusions = 0;
        for (int i=0; i<rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var p = frame.Points[i];
            if (p.Masked || !double.IsFinite(p.Field))
            {
                exclusions++;
                continue;
            }
            var r = rows[i];
            var m = frame.Fields[i];
            var row = new List<string>
            {
                Csv(p.LineName),Csv(r.Pass),Csv(r.Task),Format(r.Lon),Format(r.Lat),Format(p.X),Format(p.Y),Format(p.Field),
                m.Valid ? Format(m.Inc) : "",m.Valid ? Format(m.Dec) : "",m.Valid ? Format(m.Tof) : "",
                p.AltitudeMasked ? "" : Numeric(p.Altitude),Numeric(p.Signal),Csv(p.Status),Csv(p.Device),Csv(p.Flight),Csv(p.Block),
                leg < 0 ? "" : Csv(r.Values[leg]),(i+1).ToString(),r.Number.ToString(),p.Protected ? "1" : "0",
                Csv(frame.Flags[i].ToString()),Source.Sha256,output.Key,output.Channel,Csv(frame.Quantity),(p.Line + exclusions).ToString(),(r.SurveySegment + (mapPass >= 0 ? exclusions : 0)).ToString()
            };
            if (mapPass >= 0) row.Add(Csv(r.Values[mapPass]));
            if (raw) row.Add(Numeric(p.RawMag));
            if (date >= 0) row.Add(Csv(r.Values[date]));
            if (time >= 0) row.Add(Csv(r.Values[time]));
            csv.WriteLine(string.Join(",",row));
        }
    }
}
