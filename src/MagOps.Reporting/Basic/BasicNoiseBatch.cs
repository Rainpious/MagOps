namespace MagOps.Reporting;

public sealed partial class BasicReportStore
{
    public void BindNoiseBatch(BasicReportData data,string manifest,string expectedHash)
    {
        CheckContext();
        string path=Path.GetFullPath(manifest);
        string folder=Path.GetFullPath(StaticBatch.Folder(root,area))+Path.DirectorySeparatorChar;
        if (!path.StartsWith(folder,StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path)!="静态试验.json" ||
            string.IsNullOrWhiteSpace(expectedHash) || ReportSnapshotBuilder.Hash(path)!=expectedHash)
            throw new InvalidDataException("请选择当前工区内未变更的静态噪声批次。");
        var trial=data.Trials.SingleOrDefault(t=>string.Equals(Path.GetDirectoryName(t.Path),
            Path.GetDirectoryName(path),StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("试验结果与所选静态批次不一致。");
        var entries=trial.NoiseEvidence(expectedHash);
        data.Evidence.RemoveAll(e=>e.Role==trial.NoiseBatchRole);
        data.Evidence.AddRange(entries);
        trial.BatchHash=expectedHash;
        if(!trial.Confirmed) trial.Withdraw();
    }
}

public sealed partial class ReportTrialRecord
{
    [System.ComponentModel.DisplayName("静态批次摘要")]
    public string BatchHash {get;set;}="";
    internal string NoiseBatchRole => "静态试验附件 · "+Kind+" · "+Name;

    internal List<BasicEvidence> NoiseEvidence(string expectedHash)
    {
        string folder=System.IO.Path.GetDirectoryName(Path) ?? throw new InvalidDataException("缺少静态试验目录。");
        string manifest=System.IO.Path.Combine(folder,"静态试验.json");
        if (!File.Exists(manifest) || ReportSnapshotBuilder.Hash(manifest)!=expectedHash)
            throw new InvalidDataException("静态试验清单已变化或丢失，请重新引用。");
        var batch=StaticBatch.Open(manifest);
        var input=batch.Trial(manifest);
        if (ReportSnapshotBuilder.Hash(manifest)!=expectedHash || input.Kind!=Kind || input.Name!=Name ||
            input.StartUtc!=Start || input.EndUtc!=End || input.Conditions!=Conditions || input.SampleIntervalSeconds!=Interval ||
            !string.Equals(input.CsvPath,Path,StringComparison.OrdinalIgnoreCase) || batch.Noise!=Noise ||
            batch.Windows!=Windows || batch.Matches!=ValidMagneticPoints || !batch.Files.TryGetValue(System.IO.Path.GetFileName(Path),out string? hash) || hash!=Sha256)
            throw new InvalidDataException("静态噪声批次与试验记录不符，请重新引用。");
        List<BasicEvidence> files=[new(){Role=NoiseBatchRole,Path=manifest,Sha256=expectedHash}];
        foreach(var (file,digest) in batch.Files)
        {
            string full=System.IO.Path.Combine(folder,file);
            // The trial already owns the calculation CSV under its independent evidence role.
            if (!string.Equals(full,Path,StringComparison.OrdinalIgnoreCase))
                files.Add(new(){Role=NoiseBatchRole,Path=full,Sha256=digest});
        }
        return files;
    }

    private bool NoiseEvidenceMatches(BasicReportData data)
    {
        if (string.IsNullOrEmpty(BatchHash)) return !data.Evidence.Any(e=>e.Role==NoiseBatchRole);
        try
        {
            var actual=data.Evidence.Where(e=>e.Role==NoiseBatchRole).ToArray();
            var expected=NoiseEvidence(BatchHash);
            return actual.Length==expected.Count && expected.All(file=>actual.Any(e=>e.Sha256==file.Sha256 &&
                string.Equals(e.Path,file.Path,StringComparison.OrdinalIgnoreCase)));
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or System.Text.Json.JsonException) { return false; }
    }
}
