using MagOps.Core.Geomagnetics;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private static readonly SemaphoreSlim EngineGate = new(1,1);
    private const int AlgorithmVersion = 5;

    private static string EngineKey(string exe,CancellationToken token)
    {
        if (!File.Exists(exe) || !Path.GetFileName(exe).Equals("omscore.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请指定本机 Oasis 的 omscore.exe。");
        string gx = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(exe)!,"..","gx"));
        string[] names = ["openxyz","decorr","miclev","math","export","rangrid","gridfilt","magmap1","gridxyz"];
        return Hash(new { path = Path.GetFullPath(exe), engine = FileHash(exe,token),
            gx = names.Select(n => Path.Combine(gx,n+".gx")).Where(File.Exists).Select(p => FileHash(p,token)).ToArray() });
    }

    private string StageKey(ProcessingStep step,ProcessingArtifact? parent,string? engine,IgrfModelSet? model,string? reference)
    {
        string key = Hash(new { AlgorithmVersion, step.Tool, Source.Sha256, ProjectionKey, engine, reference,
            igrf = model?.SourceSha256, upstream = parent?.Key, upstreamResult = parent?.Digest, input = parent?.Channel,
            parameters = ProcessingCatalog.Get(step.Tool).Parameters.OrderBy(p => p.Key,StringComparer.Ordinal)
                .Select(p => new { p.Key, value = Value(step,p.Key) }).ToArray() });
        // Keep historical manifests readable. Only new runs through these stages need the extra statistics.
        if (step.Tool == "microlevel") key = Hash(new { key, microlevelReview = 2 });
        if (step.Tool == "import")
        {
            key = Hash(new { key, exchangeContinuity = 2 });
            if (hasZeroRaw && SurveyMagneticColumns.ZeroTotalCheck(Source.Columns,
                SurveyTableChannels.Find(Source.Columns,Selected(step).Field)) != null)
                key = Hash(new { key, zeroTotalPropagation = 1 });
            if (Source.Channels.ContainsKey("OasisPass")) key = Hash(new { key, spatialPassMetadata = 1 });
            if (Source.RecordedChannel != null) key = Hash(new { key, Source.RecordedChannel });
            if (Source.Columns.Any(c => c.Equals("TmiRawNt",StringComparison.OrdinalIgnoreCase) ||
                SurveyMagneticColumns.Name(c) != c ||
                SurveyMagneticColumns.SpecificChannel(c,"调平前异常") is not (null or "TmiCleanedNt")))
                key = Hash(new { key, magneticUnits = 2 });
        }
        if (step.Tool == "level" || step.Tool == "heading" && Value(step,"method") != "同轨反向复测")
            key = Hash(new { key, tripletHeightStats = 1 });
        if (step.Tool == "heading") key = Hash(new { key, lineNameSupport = 1 });
        if (step.Tool is "reduce" or "rtp") key = Hash(new { key, poleAmplitudeEvidence = 1 });
        return step.Tool == "heading" && Value(step,"holdoutLines").Length > 0
            ? Hash(new { key, holdoutSummary = 1 }) : key;
    }

    private ProcessingArtifact ExecuteStep(ProcessingStep step,ProcessingNode node,ProcessingArtifact? parent,
        OasisMapOptions options,string key,IgrfModelSet? model,string? reference,string work,IProgress<string>? progress,CancellationToken token)
    {
        string dir = Directory.CreateDirectory(Path.Combine(work,"step_"+Guid.NewGuid().ToString("N")[..10])).FullName;
        var info = new StageOutput
        {
            Key = key, Tool = step.Tool, Channel = node.Channel, Unit = node.Unit, Field = parent?.InputField ?? "",
            ReviewOnly = parent?.ReviewOnly ?? node.Channel == "GridSampledRmiNt"
        };
        if (node.Warning.Length > 0) info.Warnings.Add(node.Warning);
        if (node.IsGrid) GridStep(dir,step,parent!,info,options,progress,token);
        else PointStep(dir,step,parent,options,model,info,token);
        token.ThrowIfCancellationRequested();
        if (reference != null)
        {
            if (reference != FileHash(ReferenceGrid(step)!,token)) throw new IOException("核验期间母网格文件发生变化。");
            info.Statistics["来源文件 SHA256"] = reference;
        }
        info.Files = Fingerprints(dir,token);
        string file = Path.Combine(dir,"artifact.json");
        Save(file,info);
        string digest = FileHash(file,token);
        Directory.CreateDirectory(Cache);
        string final = Path.Combine(Cache,key[..24]+"_"+Guid.NewGuid().ToString("N")[..8]+"_"+digest[..20]);
        token.ThrowIfCancellationRequested();
        OasisMapJob.CommitDirectory(dir,final,token);
        return Artifact(final,info,node,parent,false,token);
    }

    private static ProcessingStep[] Sequence(ProcessingPlan plan,ProcessingNode[] nodes,ProcessingRunMode mode,string? targetId)
    {
        var lookup = plan.Steps.ToDictionary(s => s.Id);
        var graph = nodes.ToDictionary(n => n.StepId);
        var order = new List<ProcessingStep>();
        var seen = new HashSet<string>();
        void Include(ProcessingStep step)
        {
            if (!seen.Add(step.Id)) return;
            var node = graph[step.Id];
            if (node.Error.Length > 0) throw new InvalidDataException(node.Label + " · " + node.Error);
            if (node.SourceId != null) Include(lookup[node.SourceId]);
            order.Add(step);
        }
        if (mode is ProcessingRunMode.Single or ProcessingRunMode.Through || mode == ProcessingRunMode.Export && targetId != null)
        {
            if (targetId == null || !lookup.TryGetValue(targetId,out var target) || !target.Enabled)
                throw new InvalidDataException("请选择已启用的步骤。");
            Include(target);
        }
        else foreach (var step in plan.Steps.Where(s => s.Enabled)) Include(step);
        return order.ToArray();
    }

    public ProcessingRun Run(ProcessingPlan plan,OasisMapOptions options,ProcessingRunMode mode,string? targetId,
        Action<OasisMapProduct,CancellationToken>? exportImage,IProgress<string>? progress,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(mode)) throw new InvalidDataException("运行方式无效。");
        CheckSource(token);
        CheckShape(plan);
        plan = plan.Clone();
        options = options with { Heights = options.Heights.ToArray() };
        if (options.ExpectedProjection != null && options.ExpectedProjection != Source.Projection)
            throw new InvalidDataException("当前投影与预检不一致，请重新打开源表。");
        if (options.ProjectionMode != OasisProjectionMode.Auto && options.ProjectionMode != Source.Projection.Mode)
            throw new InvalidDataException("当前固定投影与源表不符。");
        var checks = Validate(plan);
        var nodes = checks.ToDictionary(n => n.StepId);
        var order = Sequence(plan,checks,mode,targetId);
        bool export = mode == ProcessingRunMode.Export;
        if (export)
        {
            if (exportImage == null || options.Format is not ("PNG" or "JPG")) throw new InvalidDataException("请设置图件输出格式和导出组件。");
            options.Scale.Validate();
            options.Resolution.Validate();
            if (order.All(s => s.Tool != "grid")) throw new InvalidDataException("请先添加网格化步骤。测点版本可直接打开 CSV。");
        }
        string? engine = null;
        IgrfModelSet? model = null;
        var made = new Dictionary<string,ProcessingArtifact>();
        var created = DateTime.Now;
        string stamp = Stamp();
        string final = Path.Combine(Results,"R_"+stamp);
        string work = final + ".working";
        Directory.CreateDirectory(work);
        string stage = "运行前检查";
        bool engineHeld = false;
        try
        {
            Save(Path.Combine(work,"request.json"),new { Source,plan,options,mode,targetId,created });
            int stepNumber = 0;
            foreach (var s in order)
            {
                token.ThrowIfCancellationRequested();
                var node = nodes[s.Id];
                stage = node.Label;
                var prior = node.SourceId == null ? null : made[node.SourceId];
                string? reference = ReferenceGrid(s) is { } path ? FileHash(path,token) : null;
                bool usesOasis = (node.IsGrid && reference == null) || s.Tool == "microlevel";
                if (usesOasis) engine ??= EngineKey(options.Executable,token);
                if (s.Tool == "igrf") model ??= new IgrfConfigurationService().LoadCurrent();
                string key = StageKey(s,prior,usesOasis ? engine : null,s.Tool == "igrf" ? model : null,reference);
                var hit = FindCached(key,node,prior,progress,token);
                string prefix = $"[{++stepNumber}/{order.Length}] {node.Label}";
                if (hit != null)
                {
                    progress?.Report($"{prefix} · 已核验并复用");
                    made.Add(s.Id,hit);
                    continue;
                }
                if (mode == ProcessingRunMode.Single && s.Id != targetId)
                    throw new InvalidOperationException($"上游“{node.Label}”未运行或已失效，请先执行至此。");
                if (usesOasis && !engineHeld) { EngineGate.Wait(token); engineHeld = true; }
                progress?.Report(prefix);
                made[s.Id] = ExecuteStep(s,node,prior,options,key,model,reference,work,progress,token);
            }
            string? maps = null;
            Dictionary<string,string>? outputHashes = null;
            if (export)
            {
                stage = "导出与核验";
                if (made.Values.Any(a => a.IsGrid && a.ReviewOnly))
                    throw new InvalidDataException("网格回采值再成网仅供对照。请先指定配套母网格后导出。");
                engine ??= EngineKey(options.Executable,token);
                if (!engineHeld) { EngineGate.Wait(token); engineHeld = true; }
                string folder = "Oasis_"+stamp;
                string temp = Path.Combine(work,folder);
                Export(temp,plan,order,made,options,exportImage!,progress,token);
                outputHashes = Fingerprints(temp,token);
                maps = Path.Combine(final,folder);
            }
            stage = "批次封存";
            CheckSource(token);
            foreach (var s in order)
            {
                if (ReferenceGrid(s) is { } original && FileHash(original,token) != made[s.Id].Statistics["来源文件 SHA256"])
                    throw new IOException("封存前母网格文件发生变化，请重新核验。");
            }
            if (engine != null && engine != EngineKey(options.Executable,token))
                throw new IOException("运行期间 Oasis 引擎文件发生变化，请重新运行。");
            if (model != null && model.SourceSha256 != new IgrfConfigurationService().LoadCurrent().SourceSha256)
                throw new IOException("运行期间 IGRF 模型发生变化，请重新运行。");
            var run = new ProcessingRun(final,maps,plan,options,made,Source,created,mode);
            string file = Path.Combine(work,"run.json");
            Save(file,run);
            Save(Path.Combine(work,"summary.json"),new HistoryEntry(Source.Sha256,ProjectionKey,plan.Name,created,
                export ? "已导出 · 待复核" : "试算 · " + nodes[order[^1].Id].Label,FileHash(file,token),outputHashes));
            token.ThrowIfCancellationRequested();
            OasisMapJob.CommitDirectory(work,final,token);
            return run;
        }
        catch (Exception ex)
        {
            bool cancelled = ex is OperationCanceledException;
            string evidence = work;
            try
            {
                Save(Path.Combine(work,"failure.json"),new { stage,cancelled,message=ex.Message,completed=made.Keys });
                var failed = Path.Combine(Home,cancelled ? "cancelled" : "failed",stamp);
                Directory.CreateDirectory(Path.GetDirectoryName(failed)!);
                OasisMapJob.CommitDirectory(work,failed,CancellationToken.None);
                evidence = failed;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            if (cancelled) throw;
            throw new InvalidOperationException($"{stage} 未完成。{ex.Message}\n运行记录 {evidence}",ex);
        }
        finally { if (engineHeld) EngineGate.Release(); }
    }
}
