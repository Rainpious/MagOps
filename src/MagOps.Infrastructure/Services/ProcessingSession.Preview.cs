using System.Text.Json;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private sealed record PreviewRecord(string Key,string Grid,string Sha256);

    public ProcessingPreviewData Preview(ProcessingArtifact artifact,OasisMapOptions options,
        IProgress<string>? progress,CancellationToken token)
    {
        CheckSource(token);
        VerifyArtifact(artifact,token);
        if (artifact.IsGrid)
            return new(artifact,OasisGridValues.Read(artifact.GridPath!,token));
        if (options.FirstCell < 1 || options.CellStep < 1 || options.LastCell < options.FirstCell ||
            !double.IsFinite(options.Spacing) || options.Spacing <= 0 || !double.IsFinite(options.StripLength) ||
            options.StripLength <= 0 || options.Azimuth is < 0 or >= 180 || !double.IsFinite(options.Azimuth))
            throw new InvalidDataException("请先设置有效的临时成图参数。");
        var key = Hash(new { preview = 1, artifact.Key, artifact.Digest, options.FirstCell, options.LastCell, options.CellStep,
            options.Spacing, options.Azimuth, options.StripLength, engine = EngineKey(options.Executable,token) });
        var area = Directory.CreateDirectory(Path.Combine(Home,"preview")).FullName;
        EngineGate.Wait(token);
        try
        {
            foreach (var previous in Directory.EnumerateDirectories(area,key[..24]+"_*"))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var item = Load<PreviewRecord>(Path.Combine(previous,"preview.json"));
                    string path = Child(previous,item.Grid);
                    if (item.Key == key && FileHash(path,token) == item.Sha256)
                        return new(artifact,OasisGridValues.Read(path,token));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or JsonException) { }
            }
            progress?.Report("正在临时网格化当前测点，不追加微调平或滤波…");
            var frame = ReadFrame(artifact,token);
            var survey = Survey(frame,token) with { IsLevelled = true };
            if (survey.Lines.Select(l => l.Name).Distinct().Count() < 2)
                throw new InvalidDataException("临时成图需要两条相邻实测线，可先查看散点。");
            string dir = Directory.CreateDirectory(Path.Combine(area,"temp_"+Stamp())).FullName;
            string folder = Directory.CreateDirectory(Path.Combine(dir,"input")).FullName;
            var prepared = OasisMapJob.Prepare(folder,survey,options,token);
            string file = OasisMapJob.GridPath(dir,prepared,survey,options,progress,token,out _,out _) + ".grd";
            var grid = OasisGridValues.Read(file,token);
            Save(Path.Combine(dir,"preview.json"),new PreviewRecord(key,Path.GetRelativePath(dir,file),FileHash(file,token)));
            token.ThrowIfCancellationRequested();
            OasisMapJob.CommitDirectory(dir,Path.Combine(area,key[..24]+"_"+Guid.NewGuid().ToString("N")[..8]),token);
            return new(artifact,grid);
        }
        finally { EngineGate.Release(); }
    }

    // Compare in the intersection of finite observations. Integer-cell offsets can be
    // trimmed exactly. No display interpolation or zero-filling enters a difference.
    public ProcessingComparison Compare(params ProcessingPreviewData[] views)
    {
        if (views.Length is not (2 or 4)) throw new InvalidDataException("请选择两份或四份已运行的结果。");
        var first = views[0];
        var g = first.Grid;
        static int Offset(double a,double b,double cell)
        {
            double n = (a-b)/cell;
            if (!double.IsFinite(n) || Math.Abs(n)>int.MaxValue/2 || Math.Abs(n-Math.Round(n)) > 1e-6)
                throw new InvalidDataException("格网原点错开不足整格，请使用相同网格范围重新计算。");
            return (int)Math.Round(n);
        }
        static string Family(ProcessingArtifact a) => a.Channel switch
        {
            "RoverBaseDifferenceNt" => "站差", _ when a.Channel.StartsWith("Tmi",StringComparison.Ordinal) => "总场",
            _ => a.Unit
        };
        int minX=0,minY=0,maxX=g.Width,maxY=g.Height;
        var offsets = new List<(int X,int Y)>();
        foreach (var view in views)
        {
            var a = view.Artifact;
            if (a.SourceHash != Source.Sha256 || a.ProjectionKey != ProjectionKey)
                throw new InvalidDataException("请选择相同源表、投影的结果进行比较。");
            if (a.Unit != first.Artifact.Unit || Family(a) != Family(first.Artifact))
                throw new InvalidDataException("当前结果的物理量或单位不同，不能直接相减。");
            var grid = view.Grid;
            if (grid.Cell != g.Cell) throw new InvalidDataException("格距不同，请固定相同格距后再比较。");
            int x = Offset(grid.X,g.X,g.Cell), y = Offset(grid.Y,g.Y,g.Cell);
            offsets.Add((x,y));
            minX = Math.Max(minX,x);
            minY = Math.Max(minY,y);
            maxX = Math.Min(maxX,x+grid.Width);
            maxY = Math.Min(maxY,y+grid.Height);
        }
        int width = maxX-minX, height = maxY-minY;
        if (width <= 0 || height <= 0) throw new InvalidDataException("格网没有共同覆盖区。");
        OasisMapGrid Empty() => new(width,height,g.X+minX*g.Cell,g.Y+minY*g.Cell,g.Cell,new float[checked(width*height)]);
        var grids = views.Select(_ => Empty()).ToArray();
        var difference = views.Length == 2 ? Empty() : null;
        int count = 0;
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (int y=minY; y<maxY; y++)
        for (int x=minX; x<maxX; x++)
        {
            int j = (y-minY)*width + x-minX;
            bool valid = true;
            for (int i=0; i<views.Length; i++)
            {
                var grid = views[i].Grid;
                var (left,bottom) = offsets[i];
                float v = grid.Values[(y-bottom)*grid.Width+x-left];
                grids[i].Values[j] = v;
                if (!float.IsFinite(v)) valid = false;
            }
            if (!valid)
            {
                foreach (var item in grids) item.Values[j] = float.NaN;
                if (difference != null) difference.Values[j] = float.NaN;
                continue;
            }
            count++;
            foreach (var item in grids)
            {
                low = Math.Min(low,item.Values[j]);
                high = Math.Max(high,item.Values[j]);
            }
            if (difference != null) difference.Values[j] = grids[1].Values[j]-grids[0].Values[j];
        }
        if (count == 0) throw new InvalidDataException("没有可共同比较的有效格点。");
        return new(grids,difference,low,high,count);
    }
}
