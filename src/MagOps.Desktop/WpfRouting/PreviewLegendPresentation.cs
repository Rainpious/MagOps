using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Gdi = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace MagOps.Desktop.WpfRouting;

internal static class PreviewLegendPresentation
{
    internal static void Fill(StackPanel panel, IEnumerable<PreviewLegendItem> items)
    {
        panel.Children.Clear();
        foreach (var item in items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var sample = new System.Windows.Controls.Image
            {
                Width = 34, Height = 16, Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Source = MakeSwatch(item)
            };
            DockPanel.SetDock(sample, Dock.Left);
            row.Children.Add(sample);
            row.Children.Add(new TextBlock { Text = item.Label });
            panel.Children.Add(row);
        }

        if (panel.Children.Count == 0) panel.Children.Add(new TextBlock { Text = "暂无可显示图层" });
    }

    private static BitmapSource MakeSwatch(PreviewLegendItem item)
    {
        const int width = 68, height = 32;
        using var bitmap = new Gdi.Bitmap(width, height, Imaging.PixelFormat.Format32bppPArgb);
        using (var graphics = Gdi.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = Gdi.Drawing2D.SmoothingMode.AntiAlias;
            item.Draw(graphics, 2, new Gdi.PointF(width / 2, height / 2));
        }

        var bounds = new Gdi.Rectangle(0, 0, width, height);
        var pixels = bitmap.LockBits(bounds, Imaging.ImageLockMode.ReadOnly, Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            var source = BitmapSource.Create(width, height, 192, 192, PixelFormats.Pbgra32,
                null, pixels.Scan0, pixels.Stride * height, pixels.Stride);
            source.Freeze();
            return source;
        }
        finally { bitmap.UnlockBits(pixels); }
    }
}
