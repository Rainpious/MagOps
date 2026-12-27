using System.Security.Cryptography;
using static MagOps.Reporting.ReportPlate;

namespace MagOps.Reporting;

internal sealed partial class BasicLayout
{
    private readonly HashSet<ReportPlate> retained = [];
    internal readonly HashSet<string> MissingFiles = new(StringComparer.OrdinalIgnoreCase);

    private void ReadPlates(Func<string, BasicImage?>? previousImage)
    {
        var observed = new Dictionary<string, string>();
        foreach (var plate in d.Plates.OrderBy(p => Array.IndexOf(Roles, p.Role)))
        {
            if (!Roles.Contains(plate.Role)) continue;
            string source = "图件·" + plate.Role + "·" + plate.Block;
            try
            {
                string failure;
                if (string.IsNullOrWhiteSpace(plate.Path) || !File.Exists(plate.Path))
                {
                    failure = "找不到图件：" + plate.Path;
                    if (!string.IsNullOrWhiteSpace(plate.Path)) MissingFiles.Add(Path.GetFullPath(plate.Path));
                }
                else
                {
                    if (new FileInfo(plate.Path).Length > BasicImage.MaxFileBytes)
                        throw new InvalidDataException("单幅图超过 100 MB，请改用适合印刷的分辨率。");
                    var bytes = File.ReadAllBytes(plate.Path);
                    var hash = Convert.ToHexString(SHA256.HashData(bytes));
                    bool changed = plate.Sha256.Length > 0 && !string.Equals(plate.Sha256, hash, StringComparison.OrdinalIgnoreCase);
                    Sources.Add(new((changed ? "变更未采用·" : "") + source, Path.GetFullPath(plate.Path), hash));
                    if (observed.TryGetValue(hash, out string? prior) && prior != source)
                        Issue(plate.Role, "当前文件与" + prior + " 完全相同，请核对相应来源及区块。");
                    observed[hash] = source;
                    var image = BasicImage.Read(bytes);
                    if (!changed)
                    {
                        plate.Sha256 = hash;
                        AddPlate(plate, image);
                        continue;
                    }
                    failure = Path.GetFileName(plate.Path) + " 与采用时内容不同，请核对并重新选择图件。";
                }
                Unavailable(plate, failure);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or InvalidDataException)
            {
                Unavailable(plate, Path.GetFileName(plate.Path) + "　" + ex.Message);
            }
        }

        void Unavailable(ReportPlate plate, string message)
        {
            var kept = previousImage?.Invoke(plate.Sha256);
            if (kept != null)
            {
                retained.Add(plate);
                AddPlate(plate, kept);
                message += " 本次审阅沿用工作稿中指纹相同的嵌图。";
            }
            Issue(plate.Role, message);
        }
    }
}
