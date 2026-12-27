using System.Security.Cryptography;
using System.Text.Json;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

// The table pins its calculation record. The last file written pins the complete
// table, including the batch id and that record's digest. Neither hashes itself.
internal static class QualityHeightTrace
{
    internal const string TableName = "飞高逐线统计.csv";
    internal const string BasisName = "飞高计算依据.json";
    private const string ManifestName = "飞高逐线来源.json";
    private const string Schema = "magops-flight-height-1";
    private const string Prefix = Schema + "/";
    private const string Values = "测线号,平均飞高（m）,有效点数,总点数,缺项点数,负值点数,状态";
    internal const string Header = Values + ",来源SHA256,MagOps飞高批次,MagOps飞高依据SHA256";

    internal sealed record Tile(string Path, string Sha256);
    internal sealed record Stamp(string BatchId, string DemFileSha256, Tile[] Tiles);
    private sealed record Basis(string Algorithm, Stamp Trace, string Csv, QualityFlightHeightColumns Columns,
        int? Epsg, string SourceFingerprint, string DemSha256, DemHeightOptions Options);
    private sealed record Manifest(string Version, string BatchId, string Statistics, string StatisticsSha256,
        string Basis, string BasisSha256, string SourceFingerprint, string DemSha256);
    internal sealed record Reference(string SourceHash, string Columns, bool HasDem, IReadOnlyList<ReportSource> Sources);

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        AllowDuplicateProperties = false, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    internal static Stamp Capture(QualityFlightHeightResult result)
    {
        RequireLocal(Path.GetFullPath(result.Csv), ".csv");
        var height = result.Height;
        string batch = Prefix + Guid.NewGuid().ToString("N");
        if (height.DemSha256.Length == 0) return new(batch, "", []);
        string path = Path.GetFullPath(height.Options.DemPath);
        RequireLocal(path, ".tif", ".tiff", ".terrain.json");
        if (!IsSelection(path)) return new(batch, height.DemSha256, []);

        // Resolve only the selection already used for the calculation. Importing
        // later does not read machine settings, search libraries or rebind tiles.
        string hash = ReportSnapshotBuilder.Hash(path);
        var selection = TerrainLibraryService.ReadSelection(path);
        var files = TerrainLibraryService.ResolveSelectionFiles(path);
        if (files.Count != selection.Tiles.Count || ReportSnapshotBuilder.Hash(path) != hash)
            throw new InvalidDataException("地形集合在导出时发生变化，请重新计算。");
        var tiles = files.Select((file, i) =>
        {
            string full = Path.GetFullPath(file);
            RequireLocal(full, ".tif", ".tiff");
            return new Tile(full, selection.Tiles[i].Sha256);
        }).ToArray();
        return new(batch, hash, tiles);
    }

    internal static void Seal(string directory, Stamp trace, DemHeightSnapshot height, string basisHash)
    {
        string hash = ReportSnapshotBuilder.Hash(Path.Combine(directory, TableName));
        var manifest = new Manifest(Schema, trace.BatchId, TableName, hash, BasisName, basisHash,
            height.SourceFingerprint, height.DemSha256);
        AtomicFileWriter.Write(Path.Combine(directory, ManifestName), output => JsonSerializer.Serialize(output, manifest));
    }

    internal static Reference? Read(ReportSource table, string sourceHash, bool hasValues)
    {
        try
        {
            using var reader = ReportCsvColumns.Open(table.Path);
            string[] header = reader.ReadFields() ?? [];
            string[] first = reader.ReadFields() ?? [];
            string labels = string.Join(",", header);
            bool declared = header.Any(h => h.Contains("MagOps飞高", StringComparison.OrdinalIgnoreCase)) ||
                first.Any(v => v.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase));
            string directory = Path.GetDirectoryName(table.Path)!;
            string manifestPath = Path.Combine(directory, ManifestName);
            string basisPath = Path.Combine(directory, BasisName);
            bool originalName = Path.GetFileName(table.Path).Equals(TableName, StringComparison.OrdinalIgnoreCase);
            if (originalName) RequireLocal(table.Path, ".csv");
            if (!declared)
            {
                // An unmarked external table never acquires evidence from neighbours.
                // A damaged native batch must not silently become a weak reference.
                if (labels == Values + ",来源SHA256" || originalName &&
                    (File.Exists(manifestPath) || HasTrace(basisPath)))
                    throw new InvalidDataException("飞高表缺少原生批次标记，无法沿用计算依据。请重新导出完整批次。");
                return null;
            }
            if (!originalName || labels != Header || first.Length != 10 ||
                !first[8].StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(first[8][Prefix.Length..], "N", out _) ||
                !IsHash(first[9]) || !IsHash(sourceHash))
                throw new InvalidDataException("飞高表名称、表头或批次标记不完整，请选用原生完整批次。");

            while (!reader.EndOfData)
            {
                var row = reader.ReadFields();
                if (row is not { Length: 10 } || row[7] != sourceHash || row[8] != first[8] || row[9] != first[9])
                    throw new InvalidDataException("飞高表包含不同来源或不同批次的测线，请重新导出。");
            }
            RequireLocal(manifestPath, ".json");
            RequireLocal(basisPath, ".json");
            using var stream = File.OpenRead(basisPath);
            if (Convert.ToHexString(SHA256.HashData(stream)) != first[9])
                throw new InvalidDataException("飞高计算依据与逐线表不匹配，请重新导出完整批次。");
            stream.Position = 0;
            var basis = JsonSerializer.Deserialize<Basis>(stream, ReadOptions)
                ?? throw new InvalidDataException("飞高计算依据为空。");
            if (basis.Algorithm != DemHeightSnapshot.AlgorithmVersion || basis.Trace.BatchId != first[8] ||
                basis.SourceFingerprint != sourceHash || basis.Trace.Tiles.Any(t => t is null))
                throw new InvalidDataException("飞高计算依据中的算法、批次或实飞来源不匹配。");

            // Compare with the exact closed manifest schema. No path or role from
            // a supplied manifest is ever followed, even before validation.
            var expected = new Manifest(Schema, first[8], TableName, table.Sha256, BasisName, first[9],
                sourceHash, basis.DemSha256);
            string manifestHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(expected)));
            var files = new List<ReportSource> { table, new("飞高计算依据", basisPath, first[9]) };
            files.Add(Verify("飞高逐线来源清单", manifestPath, manifestHash, ".json"));
            files.Add(Verify("实飞测点", basis.Csv, sourceHash, ".csv"));
            bool hasDem = basis.DemSha256.Length != 0;
            if (hasDem) CheckDem(basis, files);
            else if (hasValues || basis.Trace.Tiles.Length != 0 || basis.Trace.DemFileSha256.Length != 0)
                throw new InvalidDataException("飞高值缺少配套 DEM 依据，请重新计算。");

            var c = basis.Columns;
            string mapping = "原始实飞表" + (basis.Epsg is { } epsg ? $"（EPSG {epsg}）" : "") + "\n" +
                $"测线号 {Column(c.Line)}，水平坐标 X {Column(c.X)}，水平坐标 Y {Column(c.Y)}，实测海拔 {Column(c.Altitude)}";
            return new(sourceHash, mapping, hasDem, files);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            throw new InvalidDataException("飞高批次缺件、损坏或来源不可读取，请重新核对完整批次。", ex);
        }
    }

    private static void CheckDem(Basis basis, List<ReportSource> files)
    {
        string path = basis.Options.DemPath;
        var stamp = basis.Trace;
        if (!IsHash(basis.DemSha256)) throw new InvalidDataException("飞高 DEM 指纹不完整。");
        if (!IsSelection(path))
        {
            if (stamp.Tiles.Length != 0 || stamp.DemFileSha256 != basis.DemSha256)
                throw new InvalidDataException("飞高 DEM 类型或指纹不匹配。");
            files.Add(Verify("飞高 DEM", path, basis.DemSha256, ".tif", ".tiff"));
            return;
        }

        files.Add(Verify("飞高 DEM 集合", path, stamp.DemFileSha256, ".terrain.json"));
        // Check the original file and every pinned tile, not a similarly named
        // replacement from a currently connected terrain library.
        var selection = TerrainLibraryService.ReadSelection(path);
        if (stamp.Tiles.Length == 0 || selection.Tiles == null || selection.Tiles.Any(t => t is null) ||
            !selection.Tiles.Select(t => t.Sha256).SequenceEqual(stamp.Tiles.Select(t => t.Sha256)))
            throw new InvalidDataException("飞高 DEM 瓦片清单缺失或顺序有变。");
        for (int i = 0; i < stamp.Tiles.Length; i++)
        {
            var tile = stamp.Tiles[i];
            files.Add(Verify($"飞高 DEM 瓦片 {i + 1}", tile.Path, tile.Sha256, ".tif", ".tiff"));
        }
    }

    private static bool HasTrace(string path)
    {
        if (!File.Exists(path)) return false;
        RequireLocal(path, ".json");
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Trace", out _);
    }

    private static string Column(int? index) => index is >= 0 ? $"第 {index.Value + 1} 列" : "未选列";
    private static bool IsSelection(string path) => path.EndsWith(".terrain.json", StringComparison.OrdinalIgnoreCase);
    private static bool IsHash(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    private static ReportSource Verify(string role, string path, string hash, params string[] suffixes)
    {
        RequireLocal(path, suffixes);
        if (!IsHash(hash) || ReportSnapshotBuilder.Hash(path) != hash)
            throw new InvalidDataException(role + "与飞高批次不匹配或内容已变化，请重新核对。");
        return new(role, path, hash);
    }

    private static void RequireLocal(string path, params string[] suffixes)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal) || path != Path.GetFullPath(path) ||
            !suffixes.Any(s => path.EndsWith(s, StringComparison.OrdinalIgnoreCase)) ||
            OperatingSystem.IsWindows() && (path.AsSpan(2).Contains(':') ||
                new DriveInfo(path).DriveType is not (DriveType.Fixed or DriveType.Removable)))
            throw new InvalidDataException("飞高来源必须使用已绑定的本地文件，不能更换路径或文件类型。");

        string current = Path.GetPathRoot(path)!;
        foreach (string part in path[current.Length..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new InvalidDataException("飞高来源不能通过链接、联接目录或离线占位文件读取。");
        }
    }
}
