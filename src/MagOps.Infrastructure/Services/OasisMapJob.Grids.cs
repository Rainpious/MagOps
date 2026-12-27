using System.Globalization;

namespace MagOps.Infrastructure.Services;

public static partial class OasisMapJob
{
    internal sealed record GridTrial(int cellM, double? RequestedRadiusM, double? BlankingRadiusM,
        string Directory, double StripLimitM, double LongestGapM, int ComparedSections,
        OasisGapLocation? LongestStrip, double CentralGapM, int ProtectedSamples,
        OasisCoverageCheck? FilledSample, bool Accepted);

    private static double? ReadRadius(string directory)
    {
        string path = Path.Combine(directory, "rangrid.log");
        if (!File.Exists(path)) return null;
        foreach (var line in File.ReadLines(path))
        {
            if (!line.Contains("Blanking Radius", StringComparison.OrdinalIgnoreCase)) continue;
            string value = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[^1];
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double radius)
                && double.IsFinite(radius) && radius > 0) return radius;
        }
        return null;
    }

    private static string RangeGridScript(string open,int cell,double? radius) =>
        open + Setting("RANGRID.CHAN", "dT") + Setting("RANGRID.GRID", "dt.grd")
        + Setting("RANGRID.CS", F(cell))
        + (radius.HasValue ? Setting("RANGRID.BKD", F(radius.Value)) : "")
        + "GX rangrid.gx\n" + ExportGrid("dt");

    internal static OasisMapGrid HoldoutGrid(string dir,OasisSurveyInput training,OasisMapOptions o,GridTrial selected,CancellationToken token)
    {
        Directory.CreateDirectory(dir);
        Prepare(dir,training with { IsLevelled = true },o,token);
        Template(dir, ["X", "Y", "dT"]);
        double? radius = selected.BlankingRadiusM ?? selected.RequestedRadiusM;
        Execute(o.Executable,dir,"holdout",RangeGridScript(OpenSurvey,selected.cellM,radius),token,
            "survey.gdb","dt.grd","dt.xyz");
        if (radius.HasValue && ReadRadius(dir) is { } actual && Math.Abs(actual-radius.Value) > 1e-5)
            throw new InvalidDataException("留出核验网格的实际空白半径发生变化。");
        return OasisGridValues.Read(Path.Combine(dir,"dt.grd"),token);
    }

    private static (string Directory, OasisMapGrid Grid, int Cell) SelectGrid(string work, string fieldFile,
        OasisSurveyInput survey, OasisMapOptions o, List<GridTrial> attempts, IProgress<string>? progress, CancellationToken token)
    {
        double xmin = survey.Lines.Min(l => l.Points.Min(p => p.X)), xmax = survey.Lines.Max(l => l.Points.Max(p => p.X));
        double ymin = survey.Lines.Min(l => l.Points.Min(p => p.Y)), ymax = survey.Lines.Max(l => l.Points.Max(p => p.Y));
        var protectedPoints = new List<OasisCoverageCheck>();
        var evidence = new GridTrialEvidence();
        foreach (int cell in Enumerable.Range(0, (o.LastCell - o.FirstCell) / o.CellStep + 1).Select(i => o.FirstCell + i * o.CellStep))
        {
            if ((Math.Ceiling((xmax - xmin) / cell) + 3) * (Math.Ceiling((ymax - ymin) / cell) + 3) > 12000000)
                throw new InvalidDataException($"候选 {cell} m 超过单幅 1200 万格点，请调整起始格距或分区。");

            // Never shrink an automatic radius or repeat it. These are bounded retries,
            // not a change to the measured line spacing used by microlevelling.
            double? actual = null;
            int retry = 0;
            foreach (double? radius in new double?[] { null, o.Spacing * 55 / 100, o.Spacing * 70 / 100 })
            {
                token.ThrowIfCancellationRequested();
                if (radius.HasValue && (!actual.HasValue || radius.Value <= actual.Value + 1e-6)) continue;
                bool first = attempts.Count == 0;
                string folder = $"cell_{cell}" + (radius.HasValue ? $"_bkd{++retry}" : "");
                string dir = Directory.CreateDirectory(Path.Combine(work, folder)).FullName;
                progress?.Report(radius.HasValue
                    ? $"保持 {cell} m 格距，试算空白半径 {radius:0.##} m…"
                    : $"正在试算 {cell} m 格网…");
                if (first)
                {
                    File.Copy(fieldFile, Path.Combine(dir, "survey.xyz"));
                    Template(dir, ["X", "Y", "dT"]);
                }
                string open = first ? OpenSurvey : $"CURRENT Database,\"..\\cell_{o.FirstCell}\\survey.gdb\"\n";
                string script = RangeGridScript(open,cell,radius);
                string[] expected = first ? ["survey.gdb", "dt.grd", "dt.xyz"] : ["dt.grd", "dt.xyz"];
                Execute(o.Executable, dir, "grid", script, token, expected);
                actual = ReadRadius(dir);
                progress?.Report($"正在检查 {cell} m 格网的连续空隙…");
                var grid = OasisMapGrid.Read(Path.Combine(dir, "dt.grd"), Path.Combine(dir, "dt.xyz"), token);
                var r = grid.InspectCoverage(survey, o.Spacing, o.Azimuth, o.StripLength, protectedPoints, token, collect: first);
                bool accepted = r.LongestGapM < o.StripLength && r.FilledSample is null;
                attempts.Add(new(cell, radius, actual, folder, o.StripLength, r.LongestGapM, r.ComparedSections,
                    r.LongestStrip, r.CentralGapM, r.ProtectedSamples, r.FilledSample, accepted));
                WriteJson(work, "grid-trials.json", attempts);
                evidence.Save(work,dir,grid,attempts[^1],protectedPoints,token);
                if (accepted) return (dir, grid, cell);

                // Keep the original GDB, per-trial settings and log for reproduction.
                foreach (string scratch in new[] { "dt.xyz", "dt.grd", "dt.grd.gi", "dt.grd.xml" })
                    File.Delete(Path.Combine(dir, scratch));
                if (r.FilledSample != null || r.CentralGapM < o.StripLength) break;
            }
        }

        var last = attempts[^1];
        string detail = last.FilledSample is { } hole
            ? $"{hole.Reason}中心（X {hole.X:F1}，Y {hole.Y:F1}）出现新增插值，请核对缺测范围"
            : last.LongestStrip is { } strip
                ? $"测线 {strip.LeftLine} 与 {strip.RightLine} 之间连续空隙 {last.LongestGapM:G} m，起点 X {strip.StartX:F1}，Y {strip.StartY:F1}，请核对测线覆盖或调高格距上限"
                : "请核对测线覆盖";
        throw new InvalidDataException($"未找到合适的格网。最后试算 {last.cellM} m，{detail}。详见 grid-trials.json。");
    }
}
