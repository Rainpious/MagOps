using System.IO.Compression;
using System.Text;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private const double ReferenceToleranceNt = .001;
    private static string? ReferenceGrid(ProcessingStep step) =>
        step.Tool == "grid" && Value(step,"sourceGrd") is { Length: >0 } path ? Path.GetFullPath(path) : null;

    // Never unpack a path supplied by an archive. Only the one GRD payload is read,
    // into a new file owned by the current stage.
    private static string ImportGrid(string dir,string path,PointFrame frame,StageOutput info,CancellationToken token)
    {
        if (frame.Quantity != "网格回采异常") throw new InvalidDataException("请核对母网格与回采值的关系。");
        string target = Directory.CreateDirectory(Path.Combine(dir,"reference")).FullName;
        string stem = Path.Combine(target,"dt");
        using (var source = File.OpenRead(path))
        using (var zip = path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)
            ? new ZipArchive(source,ZipArchiveMode.Read,leaveOpen:true) : null)
        {
            var matches = zip?.Entries.Where(e => e.Name.EndsWith(".grd",StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (matches != null && matches.Count != 1) throw new InvalidDataException("ZIP 中应当只有一份 GRD，请单独选择目标网格。");
            var item = matches?[0];
            if ((item?.Length ?? source.Length) is < 512 or > 134217728)
                throw new InvalidDataException("请核对 GRD 大小和格式。兼容未旋转单精度网格，最多 1200 万格点。");
            using var entry = item?.Open();
            using var output = File.Open(stem+".grd",FileMode.CreateNew,FileAccess.Write);
            Stream payload = entry ?? source;
            byte[] buffer = new byte[128*1024];
            int read;
            while ((read=payload.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if (output.Position+read > 134217728) throw new InvalidDataException("GRD 解压数据超过容量限制。");
                output.Write(buffer,0,read);
            }
        }
        var grid = OasisGridValues.Read(stem+".grd",token);
        double max = 0;
        int count = 0;
        for (int i=0;i<frame.Points.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var p = frame.Points[i];
            if (p.Masked) continue;
            double value = ProcessingGridTools.Sample(grid,p.X,p.Y);
            if (!double.IsFinite(value))
                throw new InvalidDataException($"母网格不能在第 {i+1} 个测点回采，请核对范围、投影与缺测区。");
            double error = Math.Abs(value-p.Field);
            if (error > ReferenceToleranceNt)
                throw new InvalidDataException($"第 {i+1} 个测点与母网格回采相差 {error:G6} nT，超过 {ReferenceToleranceNt} nT。请核对所选原网格和通道。");
            max = Math.Max(max,error);
            count++;
        }
        if (count < 2) throw new InvalidDataException("母网格需要至少两个有效回采点核对配准。");
        info.Statistics["来源"] = "直接引用配套 GRD，未重新插值";
        info.Statistics["母网格 SHA256"] = FileHash(stem+".grd",token);
        info.Statistics["回采核验点数"] = count.ToString();
        info.Statistics["回采核验最大差 nT"] = Format(max);
        info.Statistics["允许回采差 nT"] = Format(ReferenceToleranceNt);
        info.ReviewOnly = false;
        // This companion file is for the existing map renderer. Native calculations
        // always consume the original, unchanged GRD.
        using var xyz = new StreamWriter(stem+".xyz",false,Encoding.ASCII);
        for (int row=0;row<grid.Height;row++)
        {
            token.ThrowIfCancellationRequested();
            for (int col=0;col<grid.Width;col++)
            {
                float v = grid.Values[row*grid.Width+col];
                if (float.IsFinite(v))
                    xyz.WriteLine($"{Format(grid.X+col*grid.Cell)} {Format(grid.Y+row*grid.Cell)} {Format(v)}");
            }
        }
        return stem;
    }
}
