using System.Text.Json;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private sealed record DataVersion(string Directory,string RunDirectory,string StepId,string Label,string Channel,string Unit,
        string SourceHash,string Projection,string Reason,DateTimeOffset Adopted,Dictionary<string,string> Files);
    private string VersionRoot(bool isGrid) => Path.Combine(Home,"selected",Source.Sha256[..16]+"_"+ProjectionKey[..12],isGrid?"grids":"points");
    private string? LatestPath(bool isGrid)
    {
        var home = VersionRoot(isGrid);
        return Directory.Exists(home) ? Directory.EnumerateDirectories(home,"V_*")
            .Where(p => !p.EndsWith(".working",StringComparison.Ordinal)).OrderDescending().FirstOrDefault() : null;
    }

    private DataVersion ReadVersion(string folder,CancellationToken token)
    {
        string file = Path.Combine(folder,"version.json");
        if (Load<string>(Path.Combine(folder,"version.sha256.json")) != FileHash(file,token))
            throw new IOException("采用版本清单已变化，请重新核对。");
        var version = Load<DataVersion>(file);
        if (version.Directory != folder || version.SourceHash != Source.Sha256 || version.Projection != ProjectionKey)
            throw new InvalidDataException("所选版本与当前源表或投影不匹配。");
        return version;
    }

    private string? SelectedRun(bool isGrid)
    {
        try { return LatestPath(isGrid) is { } folder ? ReadVersion(folder,default).RunDirectory : null; }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    public string? LatestVersion(bool isGrid,CancellationToken token = default)
    {
        CheckSource(token);
        if (LatestPath(isGrid) is not { } folder) return null;
        VerifyFiles(folder,ReadVersion(folder,token).Files,token);
        return folder;
    }

    // Adopting a data version is independent of publishing or registering a rendered map set.
    public string AdoptVersion(ProcessingRun run,string stepId,string? reason,CancellationToken token = default)
    {
        var verified = LoadRun(run.Directory,token);
        if (!verified.Artifacts.TryGetValue(stepId,out var chosen) ||
            !run.Artifacts.TryGetValue(stepId,out var presented) || presented.Key != chosen.Key)
            throw new InvalidDataException("该结果不属于已核验批次。请先执行至所选步骤。");
        if (chosen.ReviewOnly) throw new InvalidDataException("网格回采值和再成网结果仅供对照，请核对并采用原始母网格。");
        if (!chosen.IsGrid && !File.Exists(Path.Combine(chosen.Directory,"current.csv")))
            throw new InvalidDataException("旧批次缺少有效测点表，请重新执行后再采用。");
        if (!chosen.IsGrid && chosen.Statistics.GetValueOrDefault("有效测点") == "0")
            throw new InvalidDataException("没有可以采用的有效测点。");
        string final = Path.Combine(VersionRoot(chosen.IsGrid),"V_"+Stamp());
        string work = Directory.CreateDirectory(final+".working").FullName;
        var chain = new List<ProcessingArtifact>();
        for (ProcessingArtifact? item = chosen; item != null; item = item.SourceId is { } id ? verified.Artifacts[id] : null)
        {
            if (chain.Count >= verified.Artifacts.Count) throw new InvalidDataException("步骤引用存在循环。");
            chain.Add(item);
        }
        chain.Reverse();
        for (int i=0;i<chain.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var a = chain[i];
            var stage = Path.Combine(work,"history",$"{i+1:D2}_{a.Tool}");
            CopyFiles(a.Directory,stage,token,n => n is "artifact.json" or "changes.csv" or "protected-points.csv"
                or "protected-segments.csv" or "grid-samples.csv" or "holdout.csv" or "frame.json");
        }
        if (chosen.IsGrid)
        {
            CopyGrid(chosen.GridPath!,Path.Combine(work,"current.grd"));
            File.Copy(chosen.XyzPath!,Path.Combine(work,"current.xyz"));
        }
        else CopyFiles(chosen.Directory,work,token,n => n is "points.csv" or "current.csv" or "changes.csv");
        Save(Path.Combine(work,"processing.json"),new { verified.Plan,verified.Options,verified.Source,stepId,chain });
        var files = Fingerprints(work,token);
        foreach (var artifact in chain) VerifyArtifact(artifact,token);
        CheckSource(token);
        string manifest = Path.Combine(work,"version.json");
        Save(manifest,new DataVersion(final,verified.Directory,stepId,chosen.Label,chosen.Channel,chosen.Unit,
            Source.Sha256,ProjectionKey,reason?.Trim() ?? "",DateTimeOffset.Now,files));
        Save(Path.Combine(work,"version.sha256.json"),FileHash(manifest,token));
        token.ThrowIfCancellationRequested();
        OasisMapJob.CommitDirectory(work,final,token);
        return final;
    }
}
