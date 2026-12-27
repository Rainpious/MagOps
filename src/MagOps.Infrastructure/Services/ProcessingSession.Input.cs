using System.Globalization;
using System.IO.Compression;
using System.Text;
using MagOps.Core.Geomagnetics;
using MagOps.Core.Processing;
using Microsoft.VisualBasic.FileIO;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private readonly record struct FieldModel(double Inc, double Dec, double Tof)
    {
        internal bool Valid => double.IsFinite(Inc) && Math.Abs(Inc) <= 90 && double.IsFinite(Dec) && double.IsFinite(Tof) && Tof > 0;
    }

    private sealed record InputRow(long Number, string[] Values, CleaningPoint Point, double Lon, double Lat,
        string Pass, string SurveyPass, string Task, FieldModel Model, int SurveySegment, CleaningFlags PriorFlags, int HistoryColumn);

    private sealed record PointFrame(CleaningPoint[] Points, FieldModel[] Fields, string Field, string Quantity,
        CleaningFlags[] Flags, OasisRigaiDerivation? Derivation = null, string? AltitudeField = null)
    {
        internal bool IsTotal => Quantity is "站差" or "日变校正总场";
    }

    private InputRow[] rows = [];
    private bool hasZeroRaw;
    private OasisProjectionMode projectionMode;

    private OasisPreparation? preparation;
    public OasisPreparation Preparation => preparation ?? throw new InvalidOperationException("请先预检 CSV。");
    private static double ParseNumber(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
        && double.IsFinite(n) && Math.Abs(n) < 1e30 ? n : double.NaN;


    public ProcessingSource Open(string csv, OasisProjectionMode mode, CancellationToken token = default)
    {
        string path = Path.GetFullPath(csv);
        if (!OasisSurveyInput.IsSurveyFile(path)) throw new InvalidDataException("请选择处理用 CSV 或 CSV.GZ。");
        OasisSurveyInput.ValidateSource(path, null, token);
        string sha = FileHash(path, token);
        using var file = File.OpenRead(path);
        using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(file, CompressionMode.Decompress) : file;
        using var reader = new TextFieldParser(stream, Encoding.UTF8, true) { TrimWhiteSpace = false };
        reader.SetDelimiters(",");
        string[] header = reader.ReadFields()?.Select(s => s.Trim()).ToArray() ?? throw new InvalidDataException("CSV 没有表头。");
        CheckAuditColumns(header);
        var magnetic = new SurveyMagneticColumns(header);
        var mapping = new Dictionary<string,string>();
        int Column(string role, bool required, params string[] names)
        {
            int col = SurveyTableChannels.Find(magnetic.Names, names);
            if (col >= 0) mapping[role] = header[col];
            else if (required) throw new InvalidDataException("源表缺少 " + string.Join(" 或 ", names) + "。");
            return col;
        }
        int preferredLine = Column("Line", true, SurveyTableChannels.Line);
        int line = SurveyTableChannels.ResolveLegacyLine(path, header, preferredLine, token);
        mapping["Line"] = header[line];
        int pass = Column("LinePass",false,"LinePass"), task = Column("LineTaskId",false,"LineTaskId");
        int x = Column("X", true,"X","Easting"), y = Column("Y",true,"Y","Northing");
        int lon = Column("Longitude",true,SurveyTableChannels.Longitude), lat = Column("Latitude",true,SurveyTableChannels.Latitude);
        int date = Column("Date",false,SurveyTableChannels.Date), time = Column("Time",false,SurveyTableChannels.Time);
        int alt = Column("Altitude",false,SurveyTableChannels.Altitude), mag = Column("RawMag",false,SurveyMagneticColumns.Raw);
        int inc = Column("Inc",false,"Inc","IgrfInclinationDeg"), dec = Column("Dec",false,"Dec","IgrfDeclinationDeg");
        int tof = Column("Tof",false,"Tof","IgrfTotalFieldNt");
        int sig = Column("Signal",false,"Signal","SignalStrength","信号强度");
        int state = Column("Status",false,"Senser_sta","Sensor_sta","SensorStatus","Status","仪器状态");
        int device = Column("Device",false,"Device","DeviceId","Instrument","SerialNumber","设备号","仪器编号");
        int flight = Column("Flight",false,"Flight","FlightId","FlightNo","架次","Sortie");
        int leg = Column("SourceLeg",false,"SourceLeg","FlightLegId");
        int protectedPoint = Column("Protected",false,"MagOpsProtected");
        int priorFlags = Column("PriorFlags",false,"MagOpsFlags");
        int priorChannel = Column("PriorChannel",false,"MagOpsField");
        Column("PriorQuantity",false,"MagOpsQuantity");
        int priorSegment = Column("PriorSegment",false,"MagOpsSegment");
        int mapPass = Column("OasisPass",false,OasisPassPlan.Column);
        int priorSurveySegment = Column("PriorSurveySegment",false,"MagOpsSurveySegment");
        bool priorHeading = false;

        int block = Column("Block",false,"Block","BlockId","区块","区块号");
        int field = Column("Field", false, SurveyMagneticColumns.Main);
        if (field < 0) field = Column("Field",true,SurveyMagneticColumns.Other);
        var alternatives = Enumerable.Range(0,header.Length)
            .Where(i => i != line && header[i].Equals(header[line],StringComparison.OrdinalIgnoreCase)).ToArray();
        var fields = SurveyMagneticColumns.Main.Concat(SurveyMagneticColumns.Other)
            .Select(name => SurveyTableChannels.Find(magnetic.Names,name)).Where(i => i >= 0).Select(i => header[i]).Distinct().ToArray();
        var warnings = new List<string>();
        if (line != preferredLine)
            warnings.Add($"已跳过全列 D0 或空白的占位线号，采用第 {line+1} 列 {header[line]}。");
        // Select a usable channel only after checking the actual records.
        var records = new List<InputRow>();
        string prior = "", priorSurvey = "";
        var exchange = new ExchangeContinuity(header);
        string[]? previousRow = null;
        int segment = 0, surveySegment = 0;
        while (!reader.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            long number = reader.LineNumber;
            var values = reader.ReadFields()!;
            magnetic.Check(values, number);
            if (records.Count == 0 && magnetic.HasDeclaration)
            {
                field = magnetic.Active;
                mapping["Field"] = header[field];
            }
            string Text(int i) => i < 0 ? "" : values[i].Trim();
            double N(int i) => i < 0 ? double.NaN : ParseNumber(values[i]);
            double Required(int i) => double.IsFinite(N(i)) ? N(i) :
                throw new InvalidDataException($"第 {number} 行 {header[i]} 缺少有效数值。");
            string name = Text(line), day = Text(date), travel = Text(pass), taskId = Text(task);
            if (name.Length == 0) throw new InvalidDataException($"第 {number} 行缺少测线号。");
            if (alternatives.Any(i => Text(i) is not ("" or "D0") && Text(i) != name))
                throw new InvalidDataException($"第 {number} 行的同名线号列互相冲突。");
            // Joined LineTaskId + LinePass represents one designed line for legacy Oasis
            // gridding. Its acquisition legs remain separate for point cleaning.
            string mapTravel = taskId.Length > 0 && travel.Length > 0 && Text(mapPass).Length > 0
                ? Text(mapPass) : travel;
            string surveyId = string.Join('\u001f',name,mapTravel,taskId,day,Text(flight),Text(device),Text(block),
                taskId.Length > 0 && travel.Length > 0 ? "" : Text(leg),Text(priorSurveySegment));
            if (surveyId != priorSurvey) { surveySegment++; priorSurvey = surveyId; }
            string id = string.Join('\u001f',surveyId,travel,Text(leg),Text(priorSegment));
            if (id != prior || previousRow != null && !exchange.Adjacent(previousRow,values)) segment++;
            previousRow = values;
            prior = id;
            CleaningFlags history = CleaningFlags.None;
            if (Text(priorFlags).Length > 0 && !Enum.TryParse(Text(priorFlags),out history))
                throw new InvalidDataException($"第 {number} 行的历史处理标记无法识别。");
            if ((history & CleaningFlags.Heading) != 0 || Text(priorChannel) is "RmiHeadingCorrectedNt" or "TmiHeadingCorrectedNt")
                priorHeading = true;

            double seconds = double.NaN;
            if (time >= 0 && !string.IsNullOrEmpty(Text(time)))
            {
                try { seconds = IntermediateCsvSegmentationService.ParseSourceTime(day.Length == 0 ? "20000101" : day,Text(time)).TimeOfDay.TotalSeconds; }
                catch (FormatException) { /* A cleaning step needing time reports the missing value. */ }
            }
            var point = new CleaningPoint(Required(x),Required(y),N(field),segment,N(alt),N(mag),N(sig),seconds,
                Text(state),name,day,Text(flight),Text(device),Protected:Text(protectedPoint) == "1",Block:Text(block));
            records.Add(new(number,values,point,Required(lon),Required(lat),travel,mapTravel,taskId,new(N(inc),N(dec),N(tof)),
                surveySegment,history,magnetic.Active));
        }
        if (records.Count == 0) throw new InvalidDataException("源表没有测点。");
        var input = records.ToArray();
        if (time >= 0 && input.FirstOrDefault(r => !double.IsFinite(r.Point.Seconds)) is { } firstInvalid)
        {
            int count = input.Count(r => !double.IsFinite(r.Point.Seconds));
            warnings.Add($"{header[time]} 有 {count:N0} 行缺少有效日期或时刻，首处在第 {firstInvalid.Number} 行。请对照原件核实年月日、小时和秒，不能按行序推算时间。");
        }
        // Preflight supplies geometry and the reduction hint only. The IGRF step evaluates the
        // effective heights, dates and mask again. Never substitute this hint for stage values.
        if (!input.Any(r => double.IsFinite(r.Point.Field)))
        {
            if (magnetic.Channel != null)
                throw new InvalidDataException($"有效测点表声明的 {header[field]} 列没有有效数值，不能用其他通道替代。");
            int alternative = fields.Select(f => SurveyTableChannels.Find(header,f))
                .FirstOrDefault(i => i >= 0 && input.Any(r => double.IsFinite(ParseNumber(r.Values[i]))),-1);
            if (alternative >= 0)
            {
                warnings.Add($"首选列 {header[field]} 全空或无效，预选 {header[alternative]}。请核实通道含义。");
                field = alternative;
                mapping["Field"] = header[field];
            }
        }
        if (fields.Length > 1) warnings.Add($"源表有多个磁场列，当前使用 {header[field]}。");
        bool uncertain = !magnetic.HasDeclaration && SurveyMagneticColumns.NeedsReview(path,header[field],header);
        if (uncertain)
            warnings.Add($"文件名或回采列提示可能是处理成果。请明确 {header[field]} 的物理含义，成品回采表选择“网格回采异常”。");
        else if (!magnetic.HasDeclaration && magnetic.Names[field].Equals("rigai",StringComparison.OrdinalIgnoreCase))
            warnings.Add("请确认 rigai 是站差还是历史网格回采值。");
        if (fields.Any(f => header.Count(c => c.Equals(f,StringComparison.OrdinalIgnoreCase)) > 1))
            warnings.Add("磁场列名重复，按原有约定采用同名列的最后一列。");
        if (priorHeading) warnings.Add("当前有效点表已记录方向改正。可以复核剩余方向差，不可再叠加方向改正。");
        string kind = uncertain ? "待核实" : magnetic.Quantity ?? Infer(header[field]);
        var initial = Import(input,header,header[field],kind,"自动",mag >= 0,token,warnings);
        if (initial.IsTotal)
        {
            var model = new IgrfConfigurationService().LoadCurrent();
            bool missing = false;
            for (int i = 0; i < input.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (initial.Points[i].Masked) continue;
                try { initial.Fields[i] = Evaluate(input[i],initial.Points[i],model); }
                catch (InvalidDataException) { initial.Fields[i] = default; missing = true; }
            }
            if (missing) warnings.Add("部分日期或海拔不能计算 IGRF，请先修复、屏蔽或核实通道。");
        }
        int invalid = initial.Points.Count(p => p.Masked);
        if (invalid != 0) warnings.Add($"默认输入中有 {invalid:N0} 个无效点，保留原记录并屏蔽。");
        if (kind is not ("待核实" or "原始总场") && initial.Fields.Where((_,i) => !initial.Points[i].Masked).Any(f => !f.Valid))
            warnings.Add("部分测点缺少有效的 Inc、Dec、Tof，化极和化赤前需补齐。");
        var survey = Survey(input,initial,mode,mapping,token);
        var check = survey.ProjectionCheck!;
        OasisPreparation prep;
        try { prep = OasisPreparation.Inspect(survey,token); }
        catch (InvalidDataException)
        {
            warnings.Add("无法估算测线间距，成图前请手动核实测线参数。");
            prep = new(survey.IsLevelled,0,100,5) { Inclination = survey.Inclination, ProjectionCheck = check };
        }
        if (FileHash(path,token) != sha) throw new IOException("预检期间源表发生变化，请重新打开。");
        rows = input;
        hasZeroRaw = mag >= 0 && input.Any(r => r.Point.RawMag == 0);
        projectionMode = mode;
        preparation = prep with { FromRigai = initial.IsTotal };
        opened = new(path,sha,header[field],fields,input.Length,segment,check,warnings.ToArray())
            { Channels = mapping, Columns = header, HasHeadingCorrection = priorHeading,
                RecordedQuantity = magnetic.Quantity, RecordedChannel = magnetic.Channel };
        initialFrame = initial;
        return opened;
    }

    private static PointFrame Import(InputRow[] data,string[] columns,string field,string quantity,string altitude,
        bool rawPresent,CancellationToken token, List<string>? warnings = null)
    {
        int column = SurveyTableChannels.Find(columns,field);
        var zeroTotal = SurveyMagneticColumns.ZeroTotalCheck(columns,column);
        int zeros = 0;
        long firstZero = 0;
        int alt = altitude is "" or "自动" ? -1 : SurveyTableChannels.Find(columns,altitude);
        var points = new CleaningPoint[data.Length];
        var info = new FieldModel[data.Length];
        var flags = new CleaningFlags[data.Length];
        // An explicit change of magnetic column keeps the observation's quality and protection
        // flags. Corrections belong only to the declared column, regardless of header casing.
        const CleaningFlags observation = CleaningFlags.InvalidStatus | CleaningFlags.InvalidPosition |
            CleaningFlags.LowSignal | CleaningFlags.Stationary | CleaningFlags.Protected |
            CleaningFlags.AltitudeAnomaly | CleaningFlags.FlatAltitude | CleaningFlags.AltitudeMasked |
            CleaningFlags.AltitudeCorrected;
        for (int i = 0; i < data.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var r = data[i];
            double value = ParseNumber(r.Values[column]);
            bool masked = !double.IsFinite(value) || (quantity == "站差" && rawPresent && !(r.Point.RawMag > 0))
                || (quantity is "原始总场" or "日变校正总场" && value <= 0);
            if (zeroTotal?.Invoke(r.Values) == true)
            {
                if (zeros++ == 0) firstZero = r.Number;
                masked = true;
            }
            points[i] = r.Point with { Field = value, Masked = masked,
                Altitude = alt < 0 ? r.Point.Altitude : ParseNumber(r.Values[alt]) };
            flags[i] = r.HistoryColumn < 0 || r.HistoryColumn == column ? r.PriorFlags : r.PriorFlags & observation;
            if (masked) flags[i] |= CleaningFlags.Masked | CleaningFlags.InvalidField;
            info[i] = r.Model;
        }
        if (zeros > 0) warnings?.Add($"第 {firstZero} 行原始总场为零，已传入站差和 {field}。共屏蔽 {zeros} 点，保留源行供核对。");
        return new(points,info,field,quantity,flags,AltitudeField:alt < 0 ? null : columns[alt]);
    }

    private static FieldModel Evaluate(InputRow r, CleaningPoint p, IgrfModelSet model)
    {
        if (!double.IsFinite(p.Altitude) || p.AltitudeMasked)
            throw new InvalidDataException($"第 {r.Number} 行未提供有效海拔，不能计算主场。请修复海拔或屏蔽该测点。");
        try
        {
            var date = DateOnly.FromDateTime(IntermediateCsvSegmentationService.ParseSourceTime(p.Day ?? "","00:00:00").Date);
            var field = IgrfSphericalHarmonicEngine.Evaluate(model,r.Lat,r.Lon,p.Altitude,date);
            return new(field.InclinationDeg,field.DeclinationDeg,field.TotalNt);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        { throw new InvalidDataException($"第 {r.Number} 行无法计算 IGRF。{ex.Message}",ex); }
    }

    private static OasisSurveyInput Survey(InputRow[] data,PointFrame frame,OasisProjectionMode projection,
        IReadOnlyDictionary<string,string> mapping,CancellationToken token)
    {
        var coordinates = new OasisProjection(projection,includeUtm:true);
        var lines = new List<OasisSurveyLine>();
        double inc = 0, total = 0;
        int count = 0, lastSegment = 0;
        var inputRows = new List<long>(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var p = frame.Points[i];
            if (p.Masked || !double.IsFinite(p.Field))
            {
                if (mapping.ContainsKey("OasisPass")) lastSegment = 0;
                continue;
            }
            var r = data[i];
            var m = frame.Fields[i];
            coordinates.Check(r.Lon,r.Lat,p.X,p.Y,r.Number,m.Valid ? m.Dec : null);
            if (m.Valid) { inc += m.Inc; total += m.Tof; count++; }
            if (lastSegment != r.SurveySegment)
            {
                lines.Add(new(p.LineName!,r.SurveyPass,r.Task,[]));
                lastSegment = r.SurveySegment;
            }
            lines[^1].Points.Add(new(p.X,p.Y,p.Field));
            inputRows.Add(r.Number);
        }
        if (lines.Count == 0) throw new InvalidDataException("当前通道没有可用测点，请核对输入和屏蔽条件。");
        var (check,declination) = coordinates.Result();
        bool valid = count == check.PointCount;
        var selected = new Dictionary<string,string>(mapping) { ["Field"] = frame.Field };
        if (frame.AltitudeField != null) selected["Altitude"] = frame.AltitudeField;
        return new(lines,frame.Quantity is "已调平异常" or "网格回采异常",check.Parameters.CentralMeridian!.Value,
            valid ? inc/count : 0,declination,valid ? total/count : 0,check.MaxErrorM)
        {
            ProjectionCheck = check, RigaiDerivation = frame.Derivation,
            SourceChannels = selected, InputRows = inputRows
        };
    }

    private OasisSurveyInput Survey(PointFrame frame,CancellationToken token)
    {
        var survey = Survey(rows,frame,projectionMode,Source.Channels,token);
        if (survey.ProjectionCheck!.Parameters != Source.Projection.Parameters)
            throw new InvalidDataException("处理后投影推荐发生变化，请先明确固定工区投影再试。");
        return survey;
    }

    private PointFrame? initialFrame;

    public CleaningPoint[] ReadSamples(ProcessingArtifact? artifact = null,CancellationToken token = default)
    {
        if (artifact is { IsGrid:true }) throw new InvalidDataException("请选择测点版本。");
        if (artifact == null) return (CleaningPoint[])(initialFrame ?? throw new InvalidOperationException("请先打开源表。")).Points.Clone();
        VerifyArtifact(artifact,token);
        return ReadFrame(artifact,token).Points;
    }
    public OasisMapPoint[] ReadPoints(ProcessingArtifact? artifact = null,CancellationToken token = default)
    {
        if (artifact is { IsGrid:true }) throw new InvalidDataException("请选择测点版本。");
        if (artifact != null) VerifyArtifact(artifact,token);
        var frame = artifact == null ? initialFrame ?? throw new InvalidOperationException("请先打开源表。") : ReadFrame(artifact,token);
        var result = new List<OasisMapPoint>(frame.Points.Length);
        foreach (var p in frame.Points)
        {
            token.ThrowIfCancellationRequested();
            if (!p.Masked && double.IsFinite(p.Field)) result.Add(new(p.X,p.Y,p.Field));
        }
        return result.ToArray();
    }
}
