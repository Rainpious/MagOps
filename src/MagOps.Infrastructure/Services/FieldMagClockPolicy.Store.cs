using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MagOps.Infrastructure.Services;

public sealed class FieldMagClockPolicyConflictException(string message) : IOException(message);

public sealed partial class FieldMagClockPolicy
{
    private const string Schema = "MagOps.19T.ClockPolicy/v1";
    private sealed record Document(string Schema, string ProjectKey, string WorkareaKey, int Revision,
        ImmutableArray<FieldMagClockDecision> History);
    private sealed record DiskFile(Document Policy, string Sha256);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Checksum(Document value) => Digest(JsonSerializer.SerializeToUtf8Bytes(value, Json));

    private static string FullPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || string.IsNullOrWhiteSpace(Path.GetFileName(path)))
            throw new ArgumentException("请提供时区记录文件的绝对路径。", nameof(path));
        return Path.GetFullPath(path);
    }

    /// <summary>Read without creating folders, files or locks. Only an absent file represents no decisions.</summary>
    public static FieldMagClockPolicy Load(string absolutePath, string projectKey, string workareaKey)
    {
        var empty = Empty(projectKey, workareaKey);
        string path = FullPath(absolutePath);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(projectKey, workareaKey, path, "", 0, empty._history, empty._latest);
        }

        try
        {
            var file = JsonSerializer.Deserialize<DiskFile>(bytes, Json)
                ?? throw new InvalidDataException("19T 时区决定记录为空。");
            var doc = file.Policy;
            if (doc.Schema != Schema || doc.Revision < 1 || doc.History.IsDefault ||
                doc.Revision != doc.History.Length || Checksum(doc) != file.Sha256)
                throw new InvalidDataException("19T 时区决定记录格式、版本或校验值错误。");
            if (doc.ProjectKey != projectKey || doc.WorkareaKey != workareaKey)
                throw new InvalidDataException("19T 时区决定记录所属项目或工区不一致。");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var latest = empty._latest.ToBuilder();
            for (int i = 0; i < doc.History.Length; i++)
            {
                var d = doc.History[i];
                if (d == null || d.Revision != i + 1 || !ids.Add(d.DecisionId))
                    throw new InvalidDataException("19T 时区决定编号重复或履历顺序错误。");
                ValidateTransition(latest, d);
                latest[Key.Of(d)] = d;
            }
            return new(projectKey, workareaKey, path, Digest(bytes), doc.Revision, doc.History, latest.ToImmutable());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("19T 时区决定记录无效，已停止读取并保留原文件。", e);
        }
    }

    private FieldMagClockPolicy CheckCurrent(string path)
    {
        var current = Load(path, ProjectKey, WorkareaKey);
        if (current.Version != Version)
            throw new FieldMagClockPolicyConflictException("19T 时区决定记录已变化，请重新载入并核对。");
        return current;
    }

    /// <summary>Compare with the loaded bytes, commit a single same-directory replace and return the saved snapshot.</summary>
    public FieldMagClockPolicy Save(string absolutePath)
    {
        string path = FullPath(absolutePath);
        if (_path != null && !string.Equals(_path, path,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("请保存到已读取的时区记录路径。");
        if (!IsDirty) return CheckCurrent(path);

        var doc = new Document(Schema, ProjectKey, WorkareaKey, Revision, _history);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new DiskFile(doc, Checksum(doc)), Json);
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        // CreateNew never claims or deletes an existing lock. All policy writers use this same short-lived lock.
        using var writer = new FileStream(path + ".magops-write.lock", FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        CheckCurrent(path);
        string staged = Path.Combine(directory, $".magops-clock-{Guid.NewGuid():N}.tmp");
        bool ownsStaged = false;
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStaged = true;
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }
            var verified = Load(staged, ProjectKey, WorkareaKey);
            if (verified.Version != Digest(payload) || !verified.History.SequenceEqual(_history))
                throw new InvalidDataException("写入的 19T 时区决定记录未通过校验。");
            CheckCurrent(path);
            if (Version.Length == 0) File.Move(staged, path);
            else File.Replace(staged, path, null);
            ownsStaged = false;
            return new(ProjectKey, WorkareaKey, path, verified.Version, Revision, _history, _latest);
        }
        finally
        {
            if (ownsStaged) File.Delete(staged);
        }
    }
}
