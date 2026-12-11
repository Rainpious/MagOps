using System.Windows;
using Gdi = System.Drawing;
using WpfMedia = System.Windows.Media;

namespace MagOps.Desktop.WpfRouting;

internal static class PreviewAppearance
{
    internal static void Apply(FrameworkElement view)
    {
        bool highContrast = SystemParameters.HighContrast;
        void SetBrush(string key, Gdi.Color token, WpfMedia.Brush system)
        {
            var brush = new WpfMedia.SolidColorBrush(WpfMedia.Color.FromArgb(token.A, token.R, token.G, token.B));
            brush.Freeze();
            view.Resources[key] = highContrast ? system : brush;
        }

        view.Resources["TieFont"] = new WpfMedia.FontFamily($"{UiTheme.BodyFont.FontFamily.Name}, Segoe UI");
        view.Resources["TieTitleSize"] = UiTheme.TitleFont.SizeInPoints * (96d / 72d);
        view.Resources["TieSectionSize"] = UiTheme.SectionFont.SizeInPoints * (96d / 72d);
        view.Resources["TieBodySize"] = UiTheme.BodyFont.SizeInPoints * (96d / 72d);
        view.Resources["TieCaptionSize"] = UiTheme.CaptionFont.SizeInPoints * (96d / 72d);
        view.Resources["TieButtonHeight"] = (double)UiTheme.ButtonHeight;
        view.Resources["TieControlRadius"] = new CornerRadius(UiTheme.ControlRadius);
        view.Resources["TieCardRadius"] = new CornerRadius(UiTheme.CardRadius);
        view.Resources["TieOverlayRadius"] = new CornerRadius(UiTheme.OverlayRadius);
        view.Resources["TieDisabledOpacity"] = highContrast ? 1d : .43d;
        view.Resources["TiePressedOpacity"] = highContrast ? 1d : .72d;
        SetBrush("TieWorkspace", UiTheme.Workspace, System.Windows.SystemColors.ControlBrush);
        SetBrush("TieSurface", UiTheme.Surface, System.Windows.SystemColors.WindowBrush);
        SetBrush("TieMutedSurface", UiTheme.SurfaceMuted, System.Windows.SystemColors.ControlBrush);
        SetBrush("TieText", UiTheme.TextPrimary, System.Windows.SystemColors.WindowTextBrush);
        SetBrush("TieMuted", UiTheme.TextSecondary, System.Windows.SystemColors.WindowTextBrush);
        SetBrush("TieAccent", UiTheme.Accent, System.Windows.SystemColors.HighlightBrush);
        SetBrush("TieOnAccent", Gdi.Color.White, System.Windows.SystemColors.HighlightTextBrush);
        SetBrush("TieRule", UiTheme.Border, System.Windows.SystemColors.WindowTextBrush);
        SetBrush("TieOutline", UiTheme.BorderStrong, System.Windows.SystemColors.WindowTextBrush);
        SetBrush("TieFocus", UiTheme.AccentHover, System.Windows.SystemColors.HotTrackBrush);
        SetBrush("TieSelection", UiTheme.AccentSoft, System.Windows.SystemColors.ControlBrush);
        SetBrush("RouteLimitBackground", UiTheme.DangerSoft, System.Windows.SystemColors.WindowBrush);
        SetBrush("RouteLimitText", UiTheme.Danger, System.Windows.SystemColors.WindowTextBrush);
    }

}
