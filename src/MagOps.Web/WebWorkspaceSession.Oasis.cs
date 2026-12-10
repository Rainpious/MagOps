using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MagOps.Desktop;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record WebOasisRequest(string Context, string? Sha256, double[] Heights, string Format = "PNG",
    string Scale = "auto", double? Field = null, double? FirstDerivative = null, double? SecondDerivative = null,
    double? Spacing = null, double? Azimuth = null, int? FirstCell = null, int? CellStep = null, int? LastCell = null,
    double? StripLength = null, int? HanningPasses = null, double? Amplitude = null);

internal sealed partial class WebWorkspaceSession
{
    private static readonly Regex OasisRunName = new(@"\AOasis_[0-9]{8}_[0-9]{6}_[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions OasisJson = new(JsonSerializerDefaults.Web);
    private OasisJob? _oasisJob;

    private sealed record OasisJobState(string Status, string Message, string? Run = null);

    private sealed class OasisJob(FieldScope scope) : IProgress<string>
    {
        public readonly string Id = Guid.NewGuid().ToString("N");
        public readonly FieldScope Scope = scope;
        public readonly CancellationTokenSource Cancellation = new();
        public volatile OasisJobState State = new("running", "正在准备成图…");

        public void Report(string message) => State = new("running", message);
        public object Describe()
        {
            var state = State;
            return new { Id, state.Status, state.Message, state.Run };
        }
    }

    private sealed record OasisRunOptions(double[] Heights, string Format);
    private sealed record OasisRunDocument(string Source, string Sha256, string InputStage, int Cell, OasisRunOptions Options,
        OasisMapLegend[] Legends, string[] Comparisons);
    private sealed record OasisPublishedRun(string Id, string Source, string Sha256, string InputStage, int Cell,
        double[] Heights, string Format, OasisMapLegend[] Legends, string[] Comparisons);

    private WebProcessingProduct? FindOasisProduct(FieldScope scope)
    {
        var saved = _managementStore.Read<WebReviewLocation?>(Path.Combine(ProcessingDirectory(scope), "MagOps_网页核验位置.json"), null);
        return FindProcessingProduct(scope, saved);
    }

    private string OasisDirectory(FieldScope scope)
    {
        string path = _layout.ResolveOperationDirectory(scope.Root, "processing_oasis", scope.Area.Path);
        return ResolveArchivePath(scope.Root, path);
    }

    public object ReadOasis(string context)
    {
        lock (_gate)
        {
            var scope = FieldRegion(context);
            var product = FindOasisProduct(scope);
            string folder = OasisDirectory(scope);
            var runs = Directory.Exists(folder)
                ? Directory.EnumerateDirectories(folder, "Oasis_*").Select(Path.GetFileName)
                    .OfType<string>().Where(id => OasisRunName.IsMatch(id)).OrderDescending().Take(30)
                    .Select(id => ReadOasisResult(scope, folder, id)).OfType<OasisPublishedRun>().ToArray()
                : [];
            return new { product, engineReady = OasisMapJob.FindEngine().Length > 0, runs,
                job = _oasisJob is { } job && SameScope(scope, job.Scope) ? job.Describe() : null };
        }
    }

    public object StartOasis(WebOasisRequest request, string? uploadedPath, string? scratch)
    {
        lock (_gate)
        {
            var scope = FieldRegion(request.Context);
            if (_stopping) throw new InvalidOperationException("网页工作台正在关闭。");
            if (_oasisJob?.State.Status == "running") throw new InvalidOperationException("已有 Oasis 成图正在运行。");
            string engine = OasisMapJob.FindEngine();
            if (engine.Length == 0) throw new InvalidOperationException("未找到本机 Oasis montaj。请安装后重新打开此页。");
            if (request.Heights is not { Length: > 0 } || request.Heights.Any(h => !double.IsFinite(h) || h is < 0 or > 100000) ||
                request.Format is not ("PNG" or "JPG"))
                throw new InvalidDataException("请填写有效的上延距离（0–100000 m）及图片格式。");
            var scale = request.Scale switch
            {
                "auto" => new OasisMapScale(),
                "full" => new OasisMapScale(OasisScaleMode.Full),
                "locked" => new OasisMapScale(OasisScaleMode.Locked, request.Field ?? 0,
                    request.FirstDerivative ?? 0, request.SecondDerivative ?? 0),
                _ => throw new InvalidDataException("请选择有效的色标。")
            };
            scale.Validate();
            string input;
            if (uploadedPath is null)
            {
                var product = FindOasisProduct(scope);
                if (product is not { RouteCurrent: true } || !string.Equals(product.Sha256, request.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new TieWebConflictException("成图资料已变化。请刷新并确认本工区的处理成果。");
                input = ResolveArchivePath(scope.Root, product.Csv);
            }
            else input = uploadedPath;
            string folder = OasisDirectory(scope);
            _oasisJob?.Cancellation.Dispose();
            var job = new OasisJob(scope);
            _oasisJob = job;
            _ = Task.Run(() => RunOasis(job, request, input, uploadedPath is not null, engine, folder, scale, scratch));
            return job.Describe();
        }
    }

    public object GetOasisJob(string context, string id, bool cancel = false)
    {
        lock (_gate)
        {
            var scope = FieldRegion(context);
            if (_oasisJob is not { } job || id != job.Id || !SameScope(scope, job.Scope))
                throw new TieWebConflictException("成图任务已变化。请重新查看当前工区。");
            if (cancel && job.State.Status == "running") job.Cancellation.Cancel();
            return job.Describe();
        }
    }

    private void RunOasis(OasisJob job, WebOasisRequest request, string input, bool manual, string engine,
        string folder, OasisMapScale scale, string? scratch)
    {
        var scope = job.Scope;
        var token = job.Cancellation.Token;
        try
        {
            using var source = File.OpenRead(input);
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashDataAsync(source, token).AsTask().GetAwaiter().GetResult());
            if (!manual && !sha.Equals(request.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("处理资料已更新，请重新确认成图输入。");
            var survey = OasisSurveyInput.Read(input, token);
            if (_workspaces.ReadWorkareaSpatialContext(scope.Root, scope.Area.Path).CentralMeridian is double meridian &&
                Math.Abs(meridian - survey.Meridian) > 0.000001)
                throw new InvalidDataException("成图文件的中央子午线与当前工区不一致。请核对后重新选择。");
            var prep = OasisPreparation.Inspect(survey, token);
            double spacing = request.Spacing ?? prep.Spacing;
            int first = request.FirstCell ?? prep.FirstCell;
            int last = request.LastCell ?? (int)Math.Max(Math.Max(first, 3), Math.Ceiling(spacing / 2));
            var options = new OasisMapOptions(engine, spacing, request.Azimuth ?? Math.Round(prep.Azimuth, 2) % 180,
                first, request.CellStep ?? 1, last, request.StripLength ?? spacing, request.Heights, request.Format,
                request.HanningPasses ?? 5, request.Amplitude ?? 20) { AreaTitle = scope.Area.DisplayName, Scale = scale };
            if (manual)
            {
                string destination = ResolveArchivePath(scope.Root, Path.Combine(folder, "手选输入", sha, Path.GetFileName(input)));
                using (WorkspaceFileLock.AcquireForRoot(scope.Root))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    if (!File.Exists(destination)) File.Copy(input, destination);
                    if (GeneratedArtifactIdentity.Hash(destination) != sha)
                        throw new InvalidDataException("已保存的同名成图输入发生变化。请选择另一份文件。");
                }
                input = destination;
            }
            using var persistedSource = manual ? File.OpenRead(input) : null;
            string result = OasisMapJob.Run(input, folder, options, OasisMapImage.Export, job, token);
            string run = Path.GetFileName(result);
            try
            {
                using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
                foreach (string path in Directory.EnumerateFiles(Path.Combine(result, "maps")).Append(Path.Combine(result, "result.json")))
                    _artifacts.RegisterGeneratedFile(scope.Root, path, "oasis_magnetic_maps");
                job.State = new("completed", "单图、KMZ 和合并图已保存到本工区。", run);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
            {
                job.State = new("completed", "图件已保存，资料台账登记未完成。" + ex.Message, run);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            job.State = new("canceled", "已取消本次成图。");
        }
        catch (Exception ex)
        {
            job.State = new("failed", ex.Message);
        }
        finally
        {
            if (scratch is not null) RemoveUploadScratch(scratch);
        }
    }

    private OasisPublishedRun? ReadOasisResult(FieldScope scope, string folder, string id)
    {
        try
        {
            string manifest = ResolveArchivePath(scope.Root, Path.Combine(folder, id, "result.json"));
            if (!File.Exists(manifest)) return null;
            var result = JsonSerializer.Deserialize<OasisRunDocument>(File.ReadAllText(manifest), OasisJson);
            if (result is null || result.Options?.Format is not ("PNG" or "JPG") || result.Options.Heights is not { Length: > 0 } ||
                result.Legends is not { Length: > 0 } ||
                result.Comparisons is null) return null;
            return new(id, Path.GetFileName(result.Source) ?? "", result.Sha256, result.InputStage, result.Cell,
                result.Options.Heights.Distinct().Order().ToArray(), result.Options.Format, result.Legends, result.Comparisons);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    public string OasisFile(string context, string run, string name)
    {
        lock (_gate)
        {
            var scope = FieldRegion(context);
            string folder = OasisDirectory(scope);
            var result = OasisRunName.IsMatch(run) ? ReadOasisResult(scope, folder, run) : null;
            string format = result?.Format.ToLowerInvariant() ?? "";
            if (result is null || Path.GetFileName(name) != name || name is "." or ".." ||
                !(result.Legends.Any(l => name == l.Name + "." + format || name == l.Name + ".kmz") ||
                    result.Comparisons.Contains(name, StringComparer.Ordinal)))
                throw new InvalidDataException("此图件不属于当前工区的成图批次。");
            string file = ResolveArchivePath(scope.Root, Path.Combine(folder, run, "maps", name));
            return File.Exists(file) ? file : throw new FileNotFoundException("图件已移走，请重新读取成图批次。");
        }
    }
}
