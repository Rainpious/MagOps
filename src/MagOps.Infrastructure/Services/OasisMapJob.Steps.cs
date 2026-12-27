using System.Text;

namespace MagOps.Infrastructure.Services;

public static partial class OasisMapJob
{
    // A child process or file indexer may briefly keep the last GRD open after
    // generation. Retry the atomic rename only. Never overwrite an existing batch.
    internal static void CommitDirectory(string working, string destination, CancellationToken token)
    {
        for (int retry = 0; ; retry++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Directory.Move(working, destination);
                return;
            }
            catch (Exception e) when (retry < 6 && OperatingSystem.IsWindows() &&
                (e is UnauthorizedAccessException || e is IOException && (e.HResult & 0xffff) is 5 or 32 or 33) &&
                Directory.Exists(working) && !Path.Exists(destination))
            {
                if (token.WaitHandle.WaitOne(50 << retry)) token.ThrowIfCancellationRequested();
            }
        }
    }
    internal static void Hanning(OasisMapOptions o, string selected, CancellationToken token)
    {
        Execute(o.Executable, selected, "hanning", Setting("GRIDFILT.GRD", "dt.grd") + Setting("GRIDFILT.NEW", "hn.grd")
            + Setting("GRIDFILT.FILTSTR", "0.06,0.10,0.06,0.10,0.36,0.10,0.06,0.10,0.06") + Setting("GRIDFILT.PASS", F(o.HanningPasses))
            + Setting("GRIDFILT.MULT", "1") + Setting("GRIDFILT.DUMMY", "INTERPOLATE") + "GX gridfilt.gx\n" + ExportGrid("hn"), token, "hn.grd", "hn.xyz");
    }

    internal static void Transform(OasisMapOptions o, string selected, OasisSurveyInput survey, string stage,
        CancellationToken token, params (string Source, string Target, string Command, string Unit, string Title)[] filters)
    {
        var script = new StringBuilder();
        foreach (var filter in filters)
        {
            File.WriteAllLines(Path.Combine(selected, filter.Target + ".con"),
                [filter.Target, "0", F(survey.Inclination), F(survey.GridDeclination), F(survey.TotalField), filter.Command + " /"], Encoding.ASCII);
            script.Append(Setting("MAGMAP1.INGRD", filter.Source + ".grd")).Append(Setting("MAGMAP1.OUTGRD", filter.Target + ".grd"))
                .Append(Setting("MAGMAP1.CONFIL", filter.Target + ".con")).Append(Setting("MAGMAP1.PEX", "25")).Append(Setting("MAGMAP1.PREP", "0"))
                .Append("GX magmap1.gx\n").Append(ExportGrid(filter.Target));
        }
        Execute(o.Executable, selected, stage, script.ToString(), token,
            filters.SelectMany(f => new[] { f.Target + ".grd", f.Target + ".xyz" }).ToArray());
    }

    internal static void ExportNodes(string engine,string directory,string name,CancellationToken token) =>
        Execute(engine,directory,"nodes",ExportGrid(name),token,name + ".xyz");

    internal static string GridPath(string work,string fieldFile,OasisSurveyInput survey,OasisMapOptions options,
        IProgress<string>? progress,CancellationToken token,out OasisMapGrid grid, out GridTrial trial)
    {
        var trials = new List<GridTrial>();
        var pick = SelectGrid(work,fieldFile,survey,options,trials,progress,token);
        grid = pick.Grid;
        trial = trials[^1];
        return Path.Combine(pick.Directory,"dt");
    }
}
