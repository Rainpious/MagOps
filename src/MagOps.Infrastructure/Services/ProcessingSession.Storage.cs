using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() }
    };
    private static string FileHash(string path,CancellationToken token) => OasisMapJob.SourceHash(path,token);
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string Stamp() => $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N")[..8]}";
    private string ProjectionKey => Hash(new {projectionMode,Source.Projection.Parameters});
    private string Results => Path.Combine(Home,"runs");
    private string Plans => Path.Combine(Home,"plans");
    private string Cache => Path.Combine(Home,"cache");
    private static void Save<T>(string file,T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            JsonSerializer.Serialize(stream,value,JsonOptions);
        File.Move(temp,file);
    }
    private static T Load<T>(string file)
    {
        using var stream = File.OpenRead(file);
        return JsonSerializer.Deserialize<T>(stream,JsonOptions) ?? throw new InvalidDataException("无法读取 " + Path.GetFileName(file));
    }
    private static string Child(string parent,string file)
    {
        string path = Path.GetFullPath(file,parent);
        if (!path.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("文件不在指定的成果目录内。");
        return path;
    }

    private sealed record PlanDocument(ProcessingPlan Plan,OasisMapOptions? Options,string Source,string Projection);
    public string SavePlan(ProcessingPlan plan,OasisMapOptions? options = null)
    {
        CheckShape(plan);
        string path = Path.Combine(Plans,Stamp()+".json");
        Save(path,new PlanDocument(plan,options,Source.Sha256,ProjectionKey));
        return path;
    }
    public ProcessingPlan LoadPlan(string path)
    {
        var document = Load<PlanDocument>(Child(Plans,path));
        if (document.Source != Source.Sha256 || document.Projection != ProjectionKey)
            throw new InvalidDataException("此方案对应其他源表或投影，不能沿用其行号、保护范围与方向改正确认。");
        var plan = document.Plan;
        CheckShape(plan);
        foreach (var s in plan.Steps) ProcessingCatalog.Get(s.Tool);
        return plan;
    }

    public OasisMapOptions? LoadPlanOptions(string path)
    {
        var doc = Load<PlanDocument>(Child(Plans,path));
        return doc.Source == Source.Sha256 && doc.Projection == ProjectionKey ? doc.Options : null;
    }

    public ProcessingHistory[] ListPlans() => History(Plans,"*.json",p =>
    {
        var plan = LoadPlan(p);
        return new(p,plan.Name,File.GetCreationTime(p),$"{plan.Steps.Count} 步");
    });

    private sealed record Adoption(string Directory,string Source,string Manifest,DateTimeOffset Adopted);
    public ProcessingHistory[] ListRuns()
    {
        string adopted = Path.Combine(Home,"adoptions");
        string? current = null;
        if (Directory.Exists(adopted))
            foreach (var file in Directory.EnumerateFiles(adopted,"*.json").OrderDescending())
            {
                try { current = Load<Adoption>(file).Directory; break; }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException) { }
            }
        string? points = SelectedRun(false), grids = SelectedRun(true);
        return History(Results,"*/summary.json",p =>
        {
            var entry = Load<HistoryEntry>(p);
            if (entry.Source != Source.Sha256 || entry.Projection != ProjectionKey) return null;
            var dir = Path.GetDirectoryName(p)!;
            string status = dir == current ? "已采用" : entry.Status;
            if (points == dir) status += " · 已采用测点";
            if (grids == dir) status += " · 已采用网格";
            return new(dir,entry.Name,entry.Created,status);
        });
    }

    private sealed record HistoryEntry(string Source,string Projection,string Name,DateTime Created,string Status,string Sha256,
        Dictionary<string,string>? MapFiles);
    private static ProcessingHistory[] History(string folder,string pattern,Func<string,ProcessingHistory?> read)
    {
        if (!Directory.Exists(folder)) return [];
        var results = new List<ProcessingHistory>();
        var paths = pattern.StartsWith("*/",StringComparison.Ordinal)
            ? Directory.EnumerateDirectories(folder,"R_*").Where(d => !d.EndsWith(".working",StringComparison.Ordinal))
                .Select(d => Path.Combine(d,pattern[2..])).Where(File.Exists)
            : Directory.EnumerateFiles(folder,pattern);
        foreach (string p in paths)
        {
            try { if (read(p) is { } entry) results.Add(entry); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException) { }
        }
        return results.OrderByDescending(h => h.Created).ToArray();
    }

    private void CheckSource(CancellationToken token)
    {
        OasisSurveyInput.ValidateSource(Source.Csv,null,token);
        if (FileHash(Source.Csv,token) != Source.Sha256)
            throw new IOException("源 CSV 已变化，请重新打开后再操作。");
    }

    public ProcessingRun LoadRun(string path,CancellationToken token = default)
    {
        CheckSource(token);
        string directory = Child(Results,path);
        var entry = Load<HistoryEntry>(Path.Combine(directory,"summary.json"));
        string file = Path.Combine(directory,"run.json");
        if (entry.Sha256 != FileHash(file,token) || entry.Source != Source.Sha256 || entry.Projection != ProjectionKey)
            throw new InvalidDataException("批次记录已变化或与当前源表、投影不一致。");
        var run = Load<ProcessingRun>(file);
        if (!string.Equals(run.Directory,directory,StringComparison.OrdinalIgnoreCase) || run.Source.Sha256 != Source.Sha256)
            throw new InvalidDataException("批次路径或源表与当前工区不一致。");
        CheckShape(run.Plan);
        foreach (var a in run.Artifacts.Values) VerifyArtifact(a,token);
        if (run.MapsDirectory is { } maps)
        {
            Child(directory,maps);
            if (entry.MapFiles == null || !entry.MapFiles.ContainsKey("result.json")) throw new InvalidDataException("批次缺少成果指纹。");
            VerifyFiles(maps,entry.MapFiles,token);
        }
        return run;
    }

    public string Adopt(ProcessingRun run,CancellationToken token = default,Action<string>? register = null)
    {
        var saved = LoadRun(run.Directory,token);
        if (saved.MapsDirectory is not { } maps || saved.Mode != ProcessingRunMode.Export)
            throw new InvalidOperationException("请先导出图件并复核，再采用此批次。");
        var adoption = new Adoption(saved.Directory,Source.Sha256,FileHash(Path.Combine(maps,"result.json"),token),DateTimeOffset.Now);
        token.ThrowIfCancellationRequested();
        register?.Invoke(maps);
        Save(Path.Combine(Home,"adoptions",Stamp()+".json"),adoption);
        return maps;
    }

    private sealed class StageOutput
    {
        public string Key { get; set; } = "";
        public string Tool { get; set; } = "";
        public string Channel { get; set; } = "";
        public string Unit { get; set; } = "";
        public string Field { get; set; } = "";
        public bool ReviewOnly { get; set; }
        public string? Csv { get; set; }
        public string? Grid { get; set; }
        public string? Xyz { get; set; }
        public Dictionary<string,string> Statistics { get; set; } = new();
        public List<string> Warnings { get; set; } = [];
        public Dictionary<string,string> Files { get; set; } = new();
    }
    private static Dictionary<string,string> Fingerprints(string folder,CancellationToken token) =>
        Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories)
            .OrderBy(p => p,StringComparer.Ordinal)
            .ToDictionary(p => Path.GetRelativePath(folder,p),p => FileHash(p,token));
    private static void VerifyFiles(string folder,Dictionary<string,string> files,CancellationToken token)
    {
        if (files.Count == 0) throw new InvalidDataException("批次缺少成果文件。");
        foreach (var (relative,sha) in files)
        {
            token.ThrowIfCancellationRequested();
            var path = Child(folder,relative);
            if (!File.Exists(path) || sha != FileHash(path,token)) throw new IOException($"成果文件已变化或缺失，请重新运行。{relative}");
        }
    }

    // Stage exports also use sidecars and optional quality files. An untracked addition
    // must never silently enter a later computation, even if the GRD itself is unchanged.
    private static void VerifyStage(string dir,StageOutput info,CancellationToken token)
    {
        VerifyFiles(dir,info.Files,token);
        foreach (string path in Directory.EnumerateFiles(dir,"*",SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetRelativePath(dir,path);
            if (name != "artifact.json" && !info.Files.ContainsKey(name))
                throw new IOException($"步骤缓存出现未登记文件，请重新运行。{name}");
        }
    }

    private void VerifyArtifact(ProcessingArtifact a,CancellationToken token)
    {
        if (Source.Sha256 != a.SourceHash || a.ProjectionKey != ProjectionKey)
            throw new InvalidDataException("所选步骤与当前源表或投影不匹配。");
        var dir = Child(Cache,a.Directory);
        string file = Path.Combine(dir,"artifact.json");
        if (FileHash(file,token) != a.Digest) throw new IOException("步骤记录已改动，请重新运行。");
        var info = Load<StageOutput>(file);
        if (info.Key != a.Key || info.Tool != a.Tool || info.Channel != a.Channel || info.Unit != a.Unit || info.ReviewOnly != a.ReviewOnly ||
            Full(dir,info.Grid) != a.GridPath || Full(dir,info.Csv) != a.CsvPath || Full(dir,info.Xyz) != a.XyzPath)
            throw new InvalidDataException("步骤文件和处理记录不符。");
        VerifyStage(dir,info,token);
    }
    private static string? Full(string dir,string? name) => name == null ? null : Child(dir,name);
    private ProcessingArtifact Artifact(string dir,StageOutput info,ProcessingNode node,ProcessingArtifact? parent,
        bool reused,CancellationToken token) =>
        new(node.StepId,info.Tool,node.Label,info.Channel,info.Unit,info.Grid != null,info.Key,dir,
            Full(dir,info.Csv),Full(dir,info.Grid),Full(dir,info.Xyz),reused,info.Statistics,info.Warnings.ToArray())
        {
            SourceId = node.SourceId, SourceHash = Source.Sha256, ParentKey = parent?.Key, ReviewOnly = info.ReviewOnly,
            ProjectionKey = ProjectionKey, InputField = info.Field, Digest = FileHash(Path.Combine(dir,"artifact.json"),token)
        };

    private ProcessingArtifact? FindCached(string key,ProcessingNode node,ProcessingArtifact? parent,
        IProgress<string>? progress,CancellationToken token)
    {
        if (!Directory.Exists(Cache)) return null;
        foreach (var dir in Directory.EnumerateDirectories(Cache,key[..24]+"_*").OrderDescending())
        {
            string file = Path.Combine(dir,"artifact.json");
            if (!File.Exists(file)) continue;
            try
            {
                if (Path.GetFileName(dir).Split('_')[^1] != FileHash(file,token)[..20])
                    throw new IOException("缓存记录指纹不符。");
                var info = Load<StageOutput>(file);
                if (info.Key != key) continue;
                VerifyStage(dir,info,token);
                return Artifact(dir,info,node,parent,true,token);
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
            { progress?.Report($"已跳过失效缓存 · {node.Label} · {e.Message}"); }
        }
        return null;
    }
}
