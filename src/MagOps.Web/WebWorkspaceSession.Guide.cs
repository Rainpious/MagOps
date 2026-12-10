using System.Diagnostics;
using System.Runtime.Versioning;
using MagOps.Infrastructure.Services;

internal sealed record WebOasisHandoff(string Context, string Sha256);
internal sealed record WebProjectBrowse(string Context, bool SelectOnly = false);

internal sealed partial class WebWorkspaceSession
{
    public object ReadGuide(string context)
    {
        lock (_gate)
        {
            var scope = FieldRegion(context);
            var files = _fieldIntake.List(scope.Root).Where(row =>
               SameFieldPath(row.WorkareaPath, scope.Area.Path) && row.Status != "MISSING").ToArray();
            string directory = ProcessingDirectory(scope);
            var saved = _managementStore.Read<WebReviewLocation?>(Path.Combine(directory, "MagOps_网页核验位置.json"), null);
            var product = FindProcessingProduct(scope, saved);
            return new
            {
                fileCount = files.Length,
                reviewSaved = saved is not null && saved.SavedHash == ReviewFileHash(directory),
                product,
                canMap = product is { RouteCurrent: true }
            };
        }
    }

    public object OpenOasis(WebOasisHandoff input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            var product = FindOasisProduct(scope);
            if (product is null || !CanMapProduct(product) || !product.Sha256.Equals(input.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new TieWebConflictException("成图资料已发生变化。请在分线与处理查看当前成果。");
            var exe = TieLineFrontend.FindDesktop() ?? throw new FileNotFoundException("请从包含桌面程序的试用包打开成图。");
            var process = new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
            foreach (string value in new[] { TieLineFrontend.DesktopOasisOption, scope.Root, "--oasis-area", scope.Area.WorkareaId,
                "--oasis-csv", ResolveArchivePath(scope.Root, product.Csv), "--oasis-sha256", product.Sha256 })
                process.ArgumentList.Add(value);
            using var launched = Process.Start(process) ?? throw new InvalidOperationException("未能打开成图程序。");
            return new { message = "已打开 Oasis 成图，并带入本工区的处理结果。" };
        }
    }

    private static bool CanMapProduct(WebProcessingProduct? product) => product is { RouteCurrent: true, RouteSha256.Length: > 0 };

    private int _projectPickerOpen;

    [SupportedOSPlatform("windows")]
    public async Task<object> BrowseForProject(WebProjectBrowse input)
    {
        lock (_gate) CheckContext(input.Context);
        if (Interlocked.Exchange(ref _projectPickerOpen, 1) != 0)
            throw new InvalidOperationException("项目文件夹选择窗口已打开。");
        try
        {
            var selection = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    string title = input.SelectOnly ? "选择新项目的保存文件夹" : "选择 MagOps 项目文件夹";
                    selection.SetResult(WindowsFolderPicker.Show(title));
                }
                catch (Exception error) { selection.SetException(error); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            string? path = await selection.Task;
            lock (_gate)
            {
                CheckContext(input.Context);
                return new { canceled = path is null, path = input.SelectOnly ? path : null,
                    opened = path is null || input.SelectOnly ? null : OpenProject(new(path, input.Context)) };
            }
        }
        finally { Interlocked.Exchange(ref _projectPickerOpen, 0); }
    }
}
