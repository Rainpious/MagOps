using System.IO.Compression;
using System.Security.Cryptography;
using MagOps.Core.Coordinates;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    /// <summary>Opt in to cross-table review of an explicitly selected, original raw total
    /// field. A station difference, anomaly or processing export lacks a shared baseline.</summary>
    public ProcessingSeamReview OpenCrossSeamReview(ProcessingRun run, string stepId, CancellationToken token = default)
    {
        var source = Source;
        var input = rows;
        var review = OpenSeamReview(run, stepId, token: token);
        var step = run.Plan.Steps.Single(s => s.Id == stepId);
        var artifact = run.Artifacts[stepId];
        if (step.Tool != "import" || artifact.Tool != "import" || artifact.SourceId != null ||
            artifact.ParentKey != null || artifact.Unit != "nT" || review.CurrentChannel != "TmiRawNt" ||
            Value(step, "quantity") != "原始总场" || Value(step, "field") is "" or "自动")
            throw new InvalidDataException("跨表仅支持在输入步骤明确选择原始总场列和“原始总场”含义的测点版本。");

        static bool IsRaw(string col) => SurveyMagneticColumns.Raw.Contains(
            SurveyMagneticColumns.Name(col), StringComparer.OrdinalIgnoreCase);
        if (!source.Channels.TryGetValue("RawMag", out var field) || field != artifact.InputField ||
            !IsRaw(field) || source.Columns.Count(IsRaw) != 1 ||
            !Value(step, "field").Equals(field, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("原始磁场列不明确或存在重复，无法确认两表原始总场的含义。");

        // Use the existing classifier's processed-file and sampled-column markers even
        // for an apparent raw field. Its usual Mag branch deliberately skips that scan.
        if (source.RecordedChannel != null || source.RecordedQuantity != null || source.HasHeadingCorrection ||
            SurveyMagneticColumns.NeedsReview(source.Csv, "dT", source.Columns) ||
            source.Columns.Any(c => c.StartsWith("MagOps", StringComparison.OrdinalIgnoreCase) ||
                                    c.StartsWith("Working_", StringComparison.OrdinalIgnoreCase)) ||
            source.Fields.Any(c => !IsRaw(c) && Infer(c) != "站差"))
            throw new InvalidDataException("源表含回采或处理成果标记，不能作为跨表原始总场依据。");

        if (!ReferenceEquals(opened, source) || !ReferenceEquals(rows, input))
            throw new InvalidDataException("已切换输入，请重新选择跨表复核版本。");
        return review.BindRawSource(source, field, i => input[i].Point.RawMag, token);
    }
}

public sealed partial class ProcessingSeamReview
{
    private ProjectionParameters? crossProjection;
    private string? payloadHash;
    public string? CrossField { get; private set; }

    internal ProcessingSeamReview BindRawSource(ProcessingSource source, string field, Func<int, double> raw,
        CancellationToken token)
    {
        if (HasBaseline || SourceHash != source.Sha256 || samples.Length != source.PointCount ||
            source.Projection.Parameters.AxisOrder != XyAxisOrder.EastingNorthing)
            throw new InvalidDataException("跨表复核的源表或坐标轴不一致。");
        for (int i = 0; i < samples.Length; i++)
        {
            if ((i & 2047) == 0) token.ThrowIfCancellationRequested();
            var sample = samples[i];
            double value = raw(i);
            if (sample.RecordId != i + 1 || sample.Masked != (!double.IsFinite(value) || value <= 0) ||
                !sample.BeforeNt.Equals(value) || !sample.AfterNt.Equals(value))
                throw new InvalidDataException($"原行 {sample.SourceRow} 的测点版本与原始总场或掩膜不一致。");
        }
        // A .csv.gz container can have a different file hash while still carrying
        // exactly the same CSV. Keep the verified source hash for row ownership.
        payloadHash = source.Sha256;
        if (source.Csv.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            using var bytes = File.OpenRead(source.Csv);
            using var csv = new GZipStream(bytes, CompressionMode.Decompress);
            payloadHash = Convert.ToHexString(SHA256.HashDataAsync(csv, token).AsTask().GetAwaiter().GetResult());
            verify(token);
        }
        crossProjection = source.Projection.Parameters;
        CrossField = field;
        return this;
    }

    /// <summary>Rows and leg numbers are local to their source hash. Both sides must be
    /// opened independently by OpenCrossSeamReview. No automatic identification or editing.</summary>
    public SeamResult EvaluateCross(ProcessingSeamReview second, int firstSegmentId, int secondSegmentId,
        SeamMode mode, double azimuth, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(second);
        if (crossProjection == null || second.crossProjection == null || HasBaseline || second.HasBaseline ||
            CurrentChannel != "TmiRawNt" || second.CurrentChannel != CurrentChannel)
            throw new InvalidDataException("请从两侧分别打开已核验的原始总场输入步骤。");
        if (SourceHash.Equals(second.SourceHash, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(payloadHash, second.payloadHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("两侧指向同一源表指纹，请使用同表复核。");
        if (crossProjection != second.crossProjection)
            throw new InvalidDataException("两侧实际投影参数不同，无法直接比较原始 XY。");

        SeamLeg Selected(ProcessingSeamReview view, int id)
        {
            if (id <= 0 || id > view.Segments.Count || view.Segments[id - 1].SegmentId != id)
                throw new InvalidDataException("请按各自源表选择有效的原始测段。");
            var s = view.Segments[id - 1];
            var points = new SeamSample[s.LastRecord - s.FirstRecord + 1];
            for (int i = 0; i < points.Length; i++)
            {
                if ((i & 2047) == 0) token.ThrowIfCancellationRequested();
                // The two tables carry no verified common vertical datum. Exclude heights
                // from the engine itself, including evidence counts and window statistics.
                points[i] = view.samples[s.FirstRecord - 1 + i] with { AltitudeM = double.NaN };
            }
            return new(view.SourceHash, id, s.Line, points, s.Day, s.Flight);
        }

        var result = SeamEngine.Evaluate(Selected(this, firstSegmentId), Selected(second, secondSegmentId),
            mode, azimuth, token);
        var details = new SeamComparison[result.Details.Count];
        for (int i = 0; i < details.Length; i++)
        {
            if ((i & 2047) == 0) token.ThrowIfCancellationRequested();
            details[i] = result.Details[i] with { BeforeNt = null };
        }
        verify(token);
        second.verify(token);
        return result with
        {
            Details = details, BeforeNt = null, MedianAbsBeforeNt = null,
            Warnings = [
                "跨表仅列原始总场差，第一表减第二表。未扣除日变或主场，不能据此定改正量。",
                "未核实跨表高程基准，不列高差。行号和段号分别属于各自源表。",
                .. result.Warnings
            ]
        };
    }
}
