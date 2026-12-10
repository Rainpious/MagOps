namespace MagOps.Infrastructure.Services;

public static class TieLineFrontend
{
    public const string DesktopRouteOption = "--open-tie-project";
    public const string DesktopOasisOption = "--open-oasis-project";

    public static string? FindDesktop() => Find("桌面程序", "MagOps.exe");
    public static string? FindWeb() => Find("网页程序", "MagOps.TieLines.Web.exe");

    private static string? Find(string folder, string executable)
    {
        string home = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var parent = Path.GetDirectoryName(home);
        return new[] { Path.Combine(home, executable), Path.Combine(home, folder, executable),
            parent is null ? null : Path.Combine(parent, folder, executable) }
            .FirstOrDefault(File.Exists);
    }
}
