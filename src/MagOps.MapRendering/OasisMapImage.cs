using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using MagOps.Core.Coordinates;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

public static class OasisMapImage
{
    public static void Export(OasisMapProduct product) => Export(product, CancellationToken.None);

    public static void Export(OasisMapProduct product, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var legend = product.Legend ?? throw new InvalidDataException("缺少图例。");
        var image = product.Resolution.ImagePixels(product.Grid);
        var kmz = product.Resolution.KmzPixels(product.Grid);
        using (var raster = OasisDisplayRaster.Create(product, image, token))
        {
            raster.Save(Path.Combine(product.GridDirectory, product.Name + "_display.png"), ImageFormat.Png);
            OasisMapSheets.Single(product, legend, raster);
            if (kmz == image) WriteOverlay(product, legend, raster, token);
        }
        if (kmz != image)
        {
            using var overlay = OasisDisplayRaster.Create(product, kmz, token);
            WriteOverlay(product, legend, overlay, token);
        }
        token.ThrowIfCancellationRequested();
        if (product.Comparison.Length > 0) OasisMapSheets.Compare(product);
    }

    public static byte[] PreviewOverlay(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var tiles = new List<(ZipArchiveEntry Entry, int Row, int Column)>();
        foreach (var entry in zip.Entries.Where(item => item.FullName.StartsWith("tiles/", StringComparison.Ordinal) &&
            item.FullName.EndsWith(".png", StringComparison.Ordinal)))
        {
            string[] index = Path.GetFileNameWithoutExtension(entry.Name).Split('_');
            if (index.Length != 2 || !int.TryParse(index[0], out int row) || !int.TryParse(index[1], out int column) ||
                row is < 0 or > 12000000 || column is < 0 or > 12000000 || row % 256 != 0 || column % 256 != 0)
                throw new InvalidDataException("KMZ 的栅格分块位置无效。");
            tiles.Add((entry, row, column));
        }
        if (tiles.Count == 0 || zip.GetEntry("doc.kml") is null) throw new InvalidDataException("此 KMZ 没有可预览的覆盖图。");
        int width = 0, height = 0;
        foreach (var (entry, row, column) in tiles)
        {
            using var stream = entry.Open();
            using var tile = new Bitmap(stream);
            if (tile.Width > 1024 || tile.Height > 1024) throw new InvalidDataException("KMZ 的栅格分块尺寸无效。");
            width = Math.Max(width, column + tile.Width);
            height = Math.Max(height, row + tile.Height);
        }
        // Bound the preview only. The actual KMZ retains every full-resolution tile.
        int step = 1;
        while ((long)width * height > 12000000L * step * step || Math.Max(width, height) > 16384L * step)
            step *= 2;
        int Scaled(int v) => (v + step - 1) / step;
        using var preview = new Bitmap(Scaled(width), Scaled(height), PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(preview);
        graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        foreach (var (entry, row, column) in tiles)
        {
            using var stream = entry.Open();
            using var tile = new Bitmap(stream);
            var dest = Rectangle.FromLTRB(Scaled(column), Scaled(row), Scaled(column + tile.Width), Scaled(row + tile.Height));
            graphics.DrawImage(tile, dest, 0, 0, tile.Width, tile.Height, GraphicsUnit.Pixel);
        }
        using var data = new MemoryStream();
        preview.Save(data, ImageFormat.Png);
        return data.ToArray();
    }

    private static void WriteOverlay(OasisMapProduct product, OasisMapLegend legend, Bitmap raster, CancellationToken token)
    {
        var (_, _, folder, name, unit, _, cm, _, title) = product;
        var projection = product.ProjectionCheck?.Parameters ?? new ProjectionParameters(CentralMeridian: cm);
        string crs = product.ProjectionCheck?.Label ?? $"高斯-克吕格 {cm:G}°";
        var transform = legend.Transform!;
        XNamespace k = "http://www.opengis.net/kml/2.2", gx = "http://www.google.com/kml/ext/2.2";
        string label = transform.OasisZone != null ? legend.Caption : $"{legend.Palette} · {legend.Caption}";
        string zoneName = Path.GetFileName(transform.ZoneFile);
        var document = new XElement(k + "Document", new XElement(k + "name", title + " (" + unit + ")"),
            new XElement(k + "description", FormattableString.Invariant($"{product.AreaTitle} · {crs} · {label} · {transform.Low:G7} 至 {transform.High:G7} {unit} · {zoneName} · SHA256 {transform.ZoneSha256}")));
        using var zip = ZipFile.Open(Path.Combine(folder, name + ".kmz"), ZipArchiveMode.Create);
        zip.CreateEntryFromFile(Path.Combine(product.GridDirectory, zoneName), zoneName);
        int tileSize = Math.Min(1024, 256 * product.Resolution.KmzMultiplier);
        // Each texture is north-up. The KML quad starts at its lower left, counterclockwise.
        for (int top = 0; top < raster.Height; top += tileSize)
            for (int left = 0; left < raster.Width; left += tileSize)
            {
                token.ThrowIfCancellationRequested();
                int w = Math.Min(tileSize, raster.Width - left), h = Math.Min(tileSize, raster.Height - top);
                string href = $"tiles/{top}_{left}.png";
                using (var tile = raster.Clone(new Rectangle(left, top, w, h), PixelFormat.Format32bppArgb))
                using (var buffer = new MemoryStream())
                {
                    tile.Save(buffer, ImageFormat.Png);
                    using var file = zip.CreateEntry(href, CompressionLevel.NoCompression).Open();
                    buffer.Position = 0; buffer.CopyTo(file);
                }
                string Corner(int col, int row)
                {
                    var ll = CoordinateProjectionService.Inverse(legend.Extent!.X(col / (double)raster.Width),
                        legend.Extent.Y(1 - row / (double)raster.Height), projection);
                    return string.Create(CultureInfo.InvariantCulture, $"{ll.Longitude:F9},{ll.Latitude:F9}");
                }
                document.Add(new XElement(k + "GroundOverlay", new XElement(k + "name", name),
                    new XElement(k + "Icon", new XElement(k + "href", href)),
                    new XElement(gx + "LatLonQuad", new XElement(k + "coordinates", string.Join(" ",
                        Corner(left, top + h), Corner(left + w, top + h), Corner(left + w, top), Corner(left, top))))));
            }
        using var entry = zip.CreateEntry("doc.kml").Open();
        new XDocument(new XElement(k + "kml", new XAttribute(XNamespace.Xmlns + "gx", gx), document)).Save(entry);
    }

}
