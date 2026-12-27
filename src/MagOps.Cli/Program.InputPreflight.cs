using MagOps.Application;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;
using Microsoft.VisualBasic.FileIO;

namespace MagOps.Cli;

internal static partial class Program
{
    private static ApplicationResult<object?> PreflightField(
        WorkspaceQueries queries, ApplicationRequest request, string? input, CancellationToken token)
    {
        var blockers = new List<ApplicationError>();
        ApplicationContext? context = null;
        if (string.IsNullOrWhiteSpace(request.ProjectRoot) || string.IsNullOrWhiteSpace(request.WorkareaId))
            blockers.Add(new("PROJECT_WORKAREA_REQUIRED", "正式日变处理需要明确指定项目和工区。"));
        else
        {
            var workspace = queries.GetContext(request);
            if (!workspace.Ok) blockers.AddRange(workspace.Errors);
            else if (workspace.Context is { WorkareaId.Length: > 0 } selected)
            {
                context = selected;
                var area = workspace.Result!.Workareas.First(a => a.WorkareaId == context.WorkareaId);
                input ??= new FolderLayoutService().ResolveWorkareaFolder(context.ProjectRoot, area.Path, "workarea.field");
            }
        }

        string path = string.IsNullOrWhiteSpace(input) ? "" : Path.GetFullPath(input);
        int files = 0, uavFiles = 0, baseFiles = 0, otherFiles = 0, trackPoints = 0, basePoints = 0, eligibleBasePoints = 0;
        var examples = Array.Empty<string>();
        var unrecognizedExamples = Array.Empty<string>();
        if (!Directory.Exists(path))
            blockers.Add(new("FIELD_DIRECTORY_MISSING", "请选择可读取的外业原始数据目录。"));
        else
        {
            var discovered = new FieldDataImportService(new JsonStore()).DiscoverSourceFiles(path, recursive: true);
            files = discovered.Count;
            examples = discovered.Take(3).ToArray();
            if (files == 0)
                blockers.Add(new("FIELD_DIRECTORY_EMPTY", "目录及其子目录中未发现可读取的文件。"));
            else
            {
                token.ThrowIfCancellationRequested();
                var data = new FieldMagDataService().AnalyzeFolder(path);
                token.ThrowIfCancellationRequested();
                var recognized = data.Files.Where(file => file.RecordCount > 0 &&
                    file.SensorFamily is FieldMagSensorFamily.UavOpticalPump or FieldMagSensorFamily.Gsm19T).ToArray();
                uavFiles = recognized.Count(file => file.SensorFamily == FieldMagSensorFamily.UavOpticalPump);
                baseFiles = recognized.Count(file => file.SensorFamily == FieldMagSensorFamily.Gsm19T);
                var recognizedPaths = recognized.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var unrecognized = discovered.Where(file => !recognizedPaths.Contains(file)).ToArray();
                otherFiles = unrecognized.Length;
                unrecognizedExamples = unrecognized.Take(3).ToArray();
                trackPoints = data.UavSamples.Count(sample => sample.Longitude.HasValue && sample.Latitude.HasValue);
                basePoints = data.BaseSamples.Count;
                eligibleBasePoints = data.BaseSamples.Count(DiurnalBaseValidityGate.IsEligible);
                if (trackPoints == 0)
                    blockers.Add(new("UAV_TRACK_MISSING", "未识别到带坐标的机载磁测记录，请选择机载原始数据。"));
                if (eligibleBasePoints == 0)
                    blockers.Add(new("VALID_BASE_MISSING", "没有通过有效性检查的日变基站记录。"));
            }
        }

        string nextAction = trackPoints == 0 ? "选择包含机载原始数据的目录"
            : context is null ? "可独立识别分线候选；正式处理前指定项目和工区"
            : eligibleBasePoints == 0 ? "可核验航段；正式处理前补充合格基站数据"
            : "进入分线核验，再检查覆盖、投影和 IGRF 后生成处理用 CSV";
        return PreflightResult(context, new
        {
            inputPath = path, files, examples, uavFiles, baseFiles, otherFiles, unrecognizedExamples,
            trackPoints, basePoints, eligibleBasePoints, canReviewTracks = trackPoints > 0,
            hasFormalProductionInputs = blockers.Count == 0, nextAction
        }, blockers);
    }

    private static ApplicationResult<object?> PreflightOasis(string? input, string? requested, CancellationToken token)
    {
        string path = string.IsNullOrWhiteSpace(input) ? "" : Path.GetFullPath(input);
        var blockers = new List<ApplicationError>();
        IReadOnlyList<string> missingColumns = [];
        int lineCount = 0, pointCount = 0;
        string? fieldChannel = null;
        IReadOnlyDictionary<string, string> sourceChannels = new Dictionary<string, string>();
        OasisRigaiDerivation? rigaiDerivation = null;
        OasisProjectionCheck? projection = null;
        double? gridDeclination = null;
        string nextAction = "选择已分线的处理用 CSV";
        if (!File.Exists(path) || !OasisSurveyInput.IsSurveyFile(path))
            blockers.Add(new("OASIS_INPUT_MISSING", "请选择可读取的处理用 CSV 或 CSV.GZ。"));
        else
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var header = OasisSurveyInput.InspectHeader(path);
                missingColumns = header.MissingColumns;
                sourceChannels = header.Channels;
                if (!header.Ready)
                {
                    blockers.Add(new("OASIS_COLUMNS_MISSING", header.Message));
                    nextAction = header.HasLine ? "补齐所列字段或另选处理用 CSV" : "先分线并生成处理用 CSV";
                }
                else
                {
                    var mode = requested?.Trim().ToUpperInvariant() switch
                    {
                        null or "AUTO" => OasisProjectionMode.Auto,
                        "GK" => OasisProjectionMode.GaussKruger,
                        "3375" or "EPSG:3375" => OasisProjectionMode.Gdm2000Rso,
                        "3168" or "EPSG:3168" => OasisProjectionMode.KertauRsoMalaya,
                        "RSO-WGS84" => OasisProjectionMode.Wgs84PeninsulaRso,
                        _ => throw new InvalidDataException("成图投影可选 auto、gk、3375、3168 或 rso-wgs84。")
                    };
                    var survey = OasisSurveyInput.Read(path, mode, token);
                    projection = survey.ProjectionCheck;
                    gridDeclination = survey.GridDeclination;
                    OasisPreparation.Inspect(survey, token);
                    lineCount = survey.Lines.Select(line => line.Name).Distinct().Count();
                    pointCount = survey.Lines.Sum(line => line.Points.Count);
                    fieldChannel = survey.IsLevelled ? "dT" : "dTgz";
                    rigaiDerivation = survey.RigaiDerivation;
                    nextAction = "使用本机 Oasis 引擎成图";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or MalformedLineException)
            {
                blockers.Add(new("OASIS_INPUT_INVALID", ex.Message));
                nextAction = "核对处理用 CSV 的内容或另选文件";
            }
        }

        return PreflightResult(null, new
        {
            inputPath = path, readyForMapping = blockers.Count == 0, missingColumns, lineCount, pointCount, fieldChannel,
            sourceChannels, rigaiDerivation, projection, gridDeclination, nextAction
        }, blockers);
    }

    private static ApplicationResult<object?> PreflightResult(
        ApplicationContext? context, object details, List<ApplicationError> blockers) =>
        new(blockers.Count == 0, $"op-{Guid.NewGuid():N}", context, details, [], blockers, false, new { });
}
