using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private static void CopyFiles(string source,string destination,CancellationToken token,Func<string,bool>? select = null)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(file);
            if (select == null || select(name)) File.Copy(file,Path.Combine(destination,name));
        }
    }

    private void Export(string folder,ProcessingPlan plan,ProcessingStep[] order,Dictionary<string,ProcessingArtifact> artifacts,
        OasisMapOptions options,Action<OasisMapProduct,CancellationToken> exportImage,IProgress<string>? progress,CancellationToken token)
    {
        var anchor = new Dictionary<string,string>();
        foreach (var s in order.Where(s => artifacts[s.Id].IsGrid))
            anchor[s.Id] = s.Tool == "grid" ? s.Id : anchor[artifacts[s.Id].SourceId!];
        var roots = order.Where(s => s.Tool == "grid").ToArray();
        var branches = new List<object>();
        // Grids with different origins or spacing always get independent scales and manifests.
        for (int i = roots.Length-1; i >= 0; i--)
        {
            var rootStep = roots[i];
            string dir = i == roots.Length-1 ? folder : Path.Combine(folder,"branches","grid_"+(i+1));
            var lineage = new HashSet<string>();
            for (string? id = rootStep.Id; id != null; id = artifacts[id].SourceId) lineage.Add(id);
            var group = order.Where(s => lineage.Contains(s.Id) || anchor.GetValueOrDefault(s.Id) == rootStep.Id).ToArray();
            ExportBranch(dir,plan,group,artifacts,options,exportImage,progress,token);
            branches.Add(new { grid = rootStep.Id, result = Path.GetRelativePath(folder,Path.Combine(dir,"result.json")) });
        }
        if (branches.Count > 1)
        {
            Save(Path.Combine(folder,"branches.json"),branches);
            progress?.Report($"已分开导出 {branches.Count} 组网格。主目录为末次网格化，其余见 branches。");
        }
    }

    private void ExportBranch(string dir,ProcessingPlan plan,ProcessingStep[] group,Dictionary<string,ProcessingArtifact> made,
        OasisMapOptions o,Action<OasisMapProduct,CancellationToken> exportImage,IProgress<string>? progress,CancellationToken token)
    {
        Directory.CreateDirectory(dir);
        var gridStep = group.Single(s => s.Tool == "grid");
        var grid = made[gridStep.Id];
        var field = made[grid.SourceId!];
        var pointSteps = group.Where(s => !made[s.Id].IsGrid).ToArray();
        var micro = pointSteps.SingleOrDefault(s => s.Tool == "microlevel");
        var survey = Load<OasisSurveyInput>(Path.Combine(grid.Directory,"survey.json"));
        bool reference = ReferenceGrid(gridStep) != null;
        var attempts = reference ? [] : Load<List<OasisMapJob.GridTrial>>(Path.Combine(grid.Directory,"grid-trials.json"));
        string selected = Child(dir,reference ? "reference" : attempts[^1].Directory);
        string input = Directory.CreateDirectory(Path.Combine(dir,"input")).FullName;
        if (reference) CopyFiles(Path.Combine(grid.Directory,"reference"),selected,token);
        else
        {
            File.Copy(Path.Combine(grid.Directory,"grid-trials.json"),Path.Combine(dir,"grid-trials.json"));
            string protection=Path.Combine(grid.Directory,"grid-protection.json");
            if(File.Exists(protection))File.Copy(protection,Path.Combine(dir,"grid-protection.json"));
            foreach (var trial in attempts)
                CopyFiles(Child(grid.Directory,trial.Directory),Child(dir,trial.Directory),token);
            string gridding = Path.Combine(grid.Directory,"input");
            if (micro == null) CopyFiles(gridding,input,token);
            else
            {
                CopyFiles(made[micro.Id].Directory,input,token,n => n is not ("points.bin" or "changes.csv" or "points.csv" or "current.csv" or "artifact.json" or "frame.json"));
                File.Copy(Path.Combine(gridding,"survey.xyz"),Path.Combine(input,"gridding.xyz"));
                File.Copy(Path.Combine(gridding,"lines.json"),Path.Combine(input,"gridding-lines.json"));
            }
        }
        File.Copy(field.CsvPath!,Path.Combine(input,"points.csv"));
        File.Copy(Path.Combine(field.Directory,"current.csv"),Path.Combine(input,"current.csv"));
        File.Copy(Path.Combine(grid.Directory,"grid-samples.csv"),Path.Combine(input,"grid-samples.csv"));
        for (int i = 0; i < pointSteps.Length; i++)
        {
            var s = pointSteps[i];
            if (ProcessingCatalog.IsCleaning(s.Tool))
                File.Copy(Path.Combine(made[s.Id].Directory,"changes.csv"),Path.Combine(input,$"changes_{i+1:D2}_{s.Tool}.csv"));
        }
        var reductions = group.Where(s => s.Tool is "reduce" or "rtp" or "rte").ToArray();
        var hn = group.FirstOrDefault(s => s.Tool == "hanning");
        var reduction = reductions.FirstOrDefault();
        string method = reduction == null ? "" : made[reduction.Id].Channel == "RteGrid" ? "rte" : "rtp";
        string methodTitle = method == "" ? "" : method == "rte" ? "化赤" : "化极";
        string command = reduction == null ? "" : made[reduction.Id].Statistics["MAGMAP 指令"];
        bool directReduction = !reference && hn != null && reduction != null && made[hn.Id].SourceId == gridStep.Id &&
            made[reduction.Id].SourceId == hn.Id;
        bool alias = directReduction && group.Any(s => s.Tool is "dz1" or "dz2" && made[s.Id].SourceId == reduction!.Id);
        var cumulative = new Dictionary<string,double>();
        foreach (var s in group.Where(s => made[s.Id].IsGrid))
        {
            double start = s == gridStep ? 0 : cumulative[made[s.Id].SourceId!];
            cumulative[s.Id] = start + (s.Tool == "up" ? Number(s,"height") : 0);
        }
        var heights = group.Where(s => s.Tool == "up").Select(s => cumulative[s.Id]).ToList();
        if (alias) heights.Add(0);
        o = (reference ? o : GridSettings(gridStep,o)) with
        {
            ExpectedProjection = Source.Projection,
            HanningPasses = hn == null ? 0 : (int)Number(hn,"passes"),
            ReductionInclinationThreshold = reduction?.Tool == "reduce" ? Number(reduction,"threshold") : o.ReductionInclinationThreshold,
            RtpAmplitudeInclination = reduction?.Tool is "rtp" or "reduce" ? Number(reduction,"amplitude") : o.RtpAmplitudeInclination,
            Heights = heights.Distinct().Order().ToArray()
        };
        var set = new OasisMapJob.MapSet(dir,selected,o,token);
        var names = new Dictionary<string,string>();
        var titles = new Dictionary<string,string>();
        var productSteps = new Dictionary<string,string>();
        var reportProducts = new List<string>();
        string Unique(string name)
        {
            if (!productSteps.ContainsKey(name)) return name;
            int i = 2;
            while (productSteps.ContainsKey($"v{i}_{name}")) i++;
            return $"v{i}_{name}";
        }
        foreach (var s in group.Where(s => made[s.Id].IsGrid))
        {
            token.ThrowIfCancellationRequested();
            var a = made[s.Id];
            string parent = s == gridStep ? "survey.dT" : names[a.SourceId!];
            string parentTitle = titles.GetValueOrDefault(a.SourceId!) ?? "";
            string name, title;
            switch (s.Tool)
            {
                case "grid":
                    name = "dt";
                    title = reference ? "核验后的原始母网格" :
                        field.Tool == "microlevel" ? "微调平后磁异常 dT" :
                        field.Tool == "import" && field.Channel == "RmiFinalNt" ? "输入磁异常 dT" :
                        field.Channel == "GridSampledRmiNt" ? "回采磁异常再成网" : "处理后磁异常";
                    break;
                case "hanning":
                    name = "hn";
                    title = $"汉宁滤波（{Number(s,"passes")} 遍）";
                    break;
                case "rtp": case "rte": case "reduce":
                    name = a.Channel == "RteGrid" ? "rte" : "rtp";
                    title = name == "rte" ? "化赤" : "化极";
                    break;
                case "up":
                    double h = Number(s,"height");
                    name = HeightTag(cumulative[s.Id]);
                    title = $"{parentTitle}后上延 {h:G} m";
                    break;
                case "dz1": case "dz2":
                    bool onReduction = parent is "rte" or "rtp";
                    name = (onReduction ? HeightTag(cumulative[s.Id]) : parent) + "_" + s.Tool;
                    title = parentTitle + " · " + a.Label;
                    break;
                default: name = s.Tool; title = a.Label; break;
            }
            if (cumulative[s.Id] > 0 && s.Tool is not ("dz1" or "dz2") &&
                (s.Tool != "up" || cumulative[s.Id] > Number(s,"height")))
                title += $"（累计上延 {cumulative[s.Id]:G} m）";
            name = Unique(name);
            if (s != gridStep)
            {
                string target = Path.Combine(selected,name);
                CopyGrid(a.GridPath!,target+".grd");
                File.Copy(a.XyzPath!,target+".xyz");
                // Keep actual commands, including independent transforms and their input names.
                string details = Path.Combine(dir,"scripts",$"{names.Count:D3}_{name}");
                CopyFiles(a.Directory,details,token,n => Path.GetExtension(n) is ".con" or ".gs" or ".log");
                foreach (var script in Directory.EnumerateFiles(details))
                {
                    string dest = Path.Combine(selected,Path.GetFileName(script));
                    if (!File.Exists(dest)) File.Copy(script,dest);
                }
            }
            names[s.Id] = name;
            productSteps.Add(name,s.Id);
            titles[s.Id] = title;
            foreach (string quality in new[] { "protected-points.csv", "protected-segments.csv", "holdout.csv" })
            {
                string file = Path.Combine(a.Directory,quality);
                if (File.Exists(file))
                {
                    string qa = Directory.CreateDirectory(Path.Combine(dir,"quality")).FullName;
                    File.Copy(file,Path.Combine(qa,name+"_"+quality));
                }
            }
            set.Product(name,parent,a.Unit,title);
            if (alias && s == reduction)
            {
                set.OriginalSurface();
                productSteps.Add("up_0",hn!.Id);
            }
            if (s.Tool == "dz1" && reductions.Length == 1 && hn != null)
            {
                var chain = new HashSet<string>();
                for (string? source = a.SourceId; source != null; source = made[source].SourceId)
                    chain.Add(source);
                if (chain.Contains(hn.Id) && chain.Contains(reductions[0].Id))
                    reportProducts.Add(name);
            }
            if (s.Tool == "dz1" && directReduction && reduction != null)
            {
                var prior = made[a.SourceId!];
                if (alias && prior.StepId == reduction.Id)
                    set.ComparisonInputs[name] = ["dt","up_0",method,name];
                else if (prior.Tool == "up" && prior.SourceId == reduction.Id)
                    set.ComparisonInputs[name] = ["dt",method,parent,name];
            }
        }

        const string manifest = "processing.json";
        string SealProcessing()
        {
            // GRIDIMG or another Oasis reader can update statistics in the GRD header.
            // Seal the bytes actually delivered, after the last renderer has closed its files.
            foreach (var (id,name) in names)
            {
                var original = made[id].GridPath!;
                var rendered = Path.Combine(selected,name+".grd");
                if (FileHash(original,token) == FileHash(rendered,token)) continue;
                var before = OasisGridValues.Read(original,token);
                var after = OasisGridValues.Read(rendered,token);
                if (!ProcessingGridTools.Aligned(before,after) || !before.Values.SequenceEqual(after.Values))
                    throw new IOException($"出图期间 {name} 网格范围、有效区或数值发生变化。");
                // A referenced historical payload also retains its original header in the delivery.
                if (reference && id == grid.StepId) File.Copy(original,rendered,overwrite:true);
            }
            Save(Path.Combine(dir,manifest),new
            {
                schema = 1, plan, Source, grid = grid.StepId, productSteps,
                gridInputFile = reference ? "reference/dt.grd" : micro == null ? "input/survey.xyz" : "input/gridding.xyz",
                dataSha256 = Directory.EnumerateFiles(dir,"*",SearchOption.AllDirectories)
                    .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".grd" or ".xyz" or ".csv" or ".gs" or ".json" or ".con")
                    .Where(p => !p.EndsWith("_paint.gs",StringComparison.OrdinalIgnoreCase))
                    .Where(p => Path.GetRelativePath(dir,p).Split(Path.DirectorySeparatorChar)[0] != "branches")
                    .ToDictionary(p => Path.GetRelativePath(dir,p),p => FileHash(p,token)),
                steps = group.Select(s =>
                {
                    var a = made[s.Id];
                    return new { s.Id,s.Tool,a.SourceId,a.Key,a.ParentKey,a.Channel,a.Unit,a.InputField,
                        s.Parameters,a.Statistics,a.Warnings,a.Digest, grid = names.GetValueOrDefault(s.Id) };
                }).ToArray()
            });
            return FileHash(Path.Combine(dir,manifest),token);
        }
        string[] actions = pointSteps.Where(s => ProcessingCatalog.IsCleaning(s.Tool))
            .Select(s =>
            {
                var result = made[s.Id];
                string suffix = s.Tool == "heading" && Value(s,"confirmed") != "是" ? "（仅估计）"
                    : s.Parameters.GetValueOrDefault("action") == "仅标记" ? "（仅标记）"
                    : result.Statistics.GetValueOrDefault("本步改正点") == "0" &&
                      result.Statistics.GetValueOrDefault("本步磁场屏蔽") == "0" &&
                      result.Statistics.GetValueOrDefault("本步高程屏蔽") == "0" &&
                      result.Statistics.GetValueOrDefault("本步高程改正") == "0" ? "（未改值）" : "";
                return result.Label + suffix;
            }).ToArray();
        var metadata = new OasisMapJob.ProcessingMapInfo(field.InputField,field.Tool == "microlevel" ? "miclev" :
            field.Channel == "RmiFinalNt" ? "dT" : field.Channel, micro != null,plan.Name,grid.StepId,actions,productSteps,
            reportProducts.Count > 0, !alias && !directReduction,manifest,"",
            reportProducts.ToArray(),reduction?.Tool == "reduce",made[pointSteps[0].Id].Statistics["通道含义"],field.Channel,
            reference,ParseNumber(grid.Statistics["格距 m"]),micro == null ? null : int.Parse(made[micro.Id].Statistics["有效测点"]),
            productSteps.ToDictionary(p => p.Key,p => cumulative[p.Value]));
        OasisColourTable? table = o.Scale.Mode == OasisScaleMode.Native ? null : o.Scale.Unified ? OasisMapPalette.Table :
            OasisColourTable.Read(o.Scale.Custom!.Table);
        set.Write(Source.Csv,Source.Sha256,table,survey,attempts,method,methodTitle,command,exportImage,progress,metadata,SealProcessing);
        foreach (var name in productSteps.Keys)
        {
            if (name == "hn" && !metadata.ShowHanning) continue;
            foreach (var ext in new[] { o.Format.ToLowerInvariant(),"kmz" })
            {
                var file = new FileInfo(Path.Combine(dir,"maps",name+"."+ext));
                if (!file.Exists || file.Length == 0) throw new IOException("图件导出不完整，缺少 " + file.Name);
            }
        }
    }
}
