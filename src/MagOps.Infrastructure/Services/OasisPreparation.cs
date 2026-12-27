namespace MagOps.Infrastructure.Services;

public sealed record OasisPreparation(bool IsLevelled, double Azimuth, double Spacing, int FirstCell)
{
    public bool FromRigai { get; init; }
    public string? InputField { get; init; }
    public bool ConfirmLegacyField { get; init; }
    public string? InputSha256 { get; init; }

    public static OasisPreparation InspectFile(string path, OasisProjectionMode mode, CancellationToken token)
    {
        // Read the channel, coordinates and digest from the same version of the input.
        using var guard = File.OpenRead(path);
        return Inspect(OasisSurveyInput.Read(path,mode,token),token) with { InputSha256 = OasisMapJob.SourceHash(path,token) };
    }
    public double Inclination { get; init; }
    public OasisProjectionCheck? ProjectionCheck { get; init; }

    public string ReductionSummary(double threshold)
    {
        string method = OasisMapOptions.UsesEquatorReduction(Inclination, threshold) ? "化赤" : "化极";
        return $"平均倾角 {Inclination:0.####}°，选用{method}";
    }

    public static OasisPreparation Inspect(string path, CancellationToken token) => Inspect(OasisSurveyInput.Read(path, token), token);

    public static OasisPreparation Inspect(OasisSurveyInput survey, CancellationToken token)
    {
        var longest = survey.Lines.MaxBy(line =>
            double.Hypot(line.Points[^1].X - line.Points[0].X, line.Points[^1].Y - line.Points[0].Y))!.Points;
        double azimuth = (Math.Atan2(longest[^1].X - longest[0].X, longest[^1].Y - longest[0].Y) * 180 / Math.PI + 180) % 180;
        double rad = azimuth * Math.PI / 180;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        var tracks = survey.Lines.GroupBy(line => line.Name)
            .Select(lines => lines.SelectMany(line => line.Points).Average(point => point.X * cos - point.Y * sin)).Order().ToArray();
        var gaps = tracks.Zip(tracks.Skip(1), (first, next) => next - first).Where(gap => gap > 0).Order().ToArray();
        if (gaps.Length == 0) throw new InvalidDataException("无法从测线估算间距。");
        double spacing = Math.Max(1, Math.Round(gaps[gaps.Length / 2]));
        var points = survey.Lines.SelectMany(line => line.Points);
        double width = points.Max(point => point.X) - points.Min(point => point.X);
        double height = points.Max(point => point.Y) - points.Min(point => point.Y);
        int firstCell = 1;
        while ((Math.Ceiling(width / firstCell) + 3) * (Math.Ceiling(height / firstCell) + 3) > 12000000) firstCell++;
        token.ThrowIfCancellationRequested();
        return new(survey.IsLevelled, azimuth, spacing, firstCell)
        {
            Inclination = survey.Inclination, ProjectionCheck = survey.ProjectionCheck,
            FromRigai = survey.RigaiDerivation != null, InputField = survey.SourceChannels.GetValueOrDefault("Field"),
            ConfirmLegacyField = survey.ConfirmLegacyField
        };
    }
}
