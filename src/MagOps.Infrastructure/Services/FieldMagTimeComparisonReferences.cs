using System.Security.Cryptography;

namespace MagOps.Infrastructure.Services;

public static partial class FieldMagTimeComparisonService
{
    private sealed record FlightDay(DateTime UtcDate, int Start, int End);
    private sealed record Flight(string SourceFile, UavMagCanonicalSample[] Rows, FlightDay[] Days);
    private sealed record ReferencePool(FieldMagTimeReference[] References, Flight[] Flights);

    private static ReferencePool GetReferences(FieldMagFolderAnalysis analysis,
        FieldMagTimeComparisonOptions options, CancellationToken token)
    {
        var sources = analysis.Files
            .Where(f => f.SensorFamily == FieldMagSensorFamily.UavOpticalPump)
            .ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var bySource = new Dictionary<string, List<UavMagCanonicalSample>>(StringComparer.OrdinalIgnoreCase);
        var selected = options.UavSourceFiles?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var confirmed = options.ConfirmedUavUtcSources is null ? null
            : new Dictionary<string, string>(options.ConfirmedUavUtcSources, StringComparer.OrdinalIgnoreCase);
        int index = 0;
        foreach (var row in analysis.UavSamples)
        {
            if ((index++ & 4095) == 0) token.ThrowIfCancellationRequested();
            if (selected != null && !selected.Contains(row.SourceFile)) continue;
            if (!bySource.TryGetValue(row.SourceFile, out var items)) bySource.Add(row.SourceFile, items = []);
            items.Add(row);
        }
        foreach (var scan in sources.Values)
        {
            if (selected != null && !selected.Contains(scan.Path)) continue;
            if (scan.DataRole == FieldMagDataRole.Raw || selected != null) bySource.TryAdd(scan.Path, []);
        }
        if (selected != null && selected.Except(bySource.Keys, StringComparer.OrdinalIgnoreCase).Any())
            throw new ArgumentException("所选机载来源不属于当前工区分析。", nameof(options));
        var references = new List<FieldMagTimeReference>();
        var flights = new List<Flight>();
        foreach (var (file, rows) in bySource)
        {
            token.ThrowIfCancellationRequested();
            sources.TryGetValue(file, out var scan);
            string? confirmation = null;
            confirmed?.TryGetValue(file, out confirmation);
            var (status, evidence) = InspectReference(scan, confirmation, token);
            // Match DiurnalCorrectionExportService.IsEligibleRover, retaining all source records at a shared instant.
            var eligible = rows.Where(FieldMagCoverageService.IsEligibleRover)
                .OrderBy(x => x.TimestampUtc).ThenBy(x => x.SourceRecord).ToArray();
            bool reliable = status is FieldMagTimeReferenceStatus.ExplicitUtc or FieldMagTimeReferenceStatus.ConfirmedUtc;
            references.Add(new(file, scan?.SourceContentSha256 ?? "", status, evidence, rows.Count, eligible.Length,
                reliable && rows.Count != 0 ? rows.Min(x => x.TimestampUtc).ToUniversalTime() : null,
                reliable && rows.Count != 0 ? rows.Max(x => x.TimestampUtc).ToUniversalTime() : null));
            if (!reliable || eligible.Length == 0) continue;
            var days = new List<FlightDay>();
            for (int start = 0; start < eligible.Length;)
            {
                DateTime date = eligible[start].TimestampUtc.UtcDateTime.Date;
                int end = start + 1;
                while (end < eligible.Length && eligible[end].TimestampUtc.UtcDateTime.Date == date)
                {
                    if ((end & 4095) == 0) token.ThrowIfCancellationRequested();
                    end++;
                }
                days.Add(new(date, start, end));
                start = end;
            }
            flights.Add(new(file, eligible, days.ToArray()));
        }
        return new(references.ToArray(), flights.ToArray());
    }

    private static (FieldMagTimeReferenceStatus Status, string Evidence) InspectReference(
        FieldMagFileScan? scan, string? confirmation, CancellationToken token)
    {
        if (scan == null || string.IsNullOrEmpty(scan.SourceContentSha256))
            return (FieldMagTimeReferenceStatus.SourceUnavailable, "缺少可核验的原始机载文件摘要");
        if (confirmation != null && !string.Equals(confirmation, scan.SourceContentSha256, StringComparison.OrdinalIgnoreCase))
            return (FieldMagTimeReferenceStatus.SourceChanged, "人工确认对应另一版本的机载文件");

        // The source was parsed with strict record boundaries and clock metadata. Avoid interpreting
        // arbitrary text a second time, but revalidate the original bytes before trusting the snapshot.
        try
        {
            using var stream = new FileStream(scan.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[65536];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, count);
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(scan.SourceContentSha256, StringComparison.OrdinalIgnoreCase))
                return (FieldMagTimeReferenceStatus.SourceChanged, "机载源文件已变化，请重新扫描");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (FieldMagTimeReferenceStatus.SourceUnavailable, "当前无法核验机载源文件");
        }
        if (scan.UavAcquisitionSession is not { } session ||
            session.AcquisitionSessionId != FieldMagDataService.UavSessionId(scan.SourceContentSha256))
            return (FieldMagTimeReferenceStatus.SourceUnavailable, "缺少本次时钟核验记录，请重新扫描该机载来源");
        if (session.ReferenceStatus != FieldMagTimeReferenceStatus.Unverified || confirmation == null)
            return (session.ReferenceStatus, session.Evidence);
        if (session.SourceTimeBasis != "Unknown")
            return (FieldMagTimeReferenceStatus.Conflicting, "人工确认与机载来源的时区标记不一致，请核实");
        return (FieldMagTimeReferenceStatus.ConfirmedUtc, "原文件及 UTC 时基已由调用方核实");
    }

}
