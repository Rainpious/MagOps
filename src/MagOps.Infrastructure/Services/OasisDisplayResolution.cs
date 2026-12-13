namespace MagOps.Infrastructure.Services;

public sealed record OasisDisplayResolution(int ImageMultiplier = 8, int KmzMultiplier = 8)
{
    public static IReadOnlyList<int> Choices { get; } = Array.AsReadOnly(new[] { 1, 2, 4, 8, 16 });

    public void Validate()
    {
        if (!Choices.Contains(ImageMultiplier) || !Choices.Contains(KmzMultiplier))
            throw new InvalidDataException($"图片和 KMZ 的显示倍率可分别选择 {string.Join("、", Choices)} 倍。");
    }

    public void ValidateRasterSize(OasisMapGrid grid)
    {
        foreach (var (name, pixels) in new[] { ("图片", ImagePixels(grid)), ("KMZ", KmzPixels(grid)) })
            if ((long)pixels.Width * pixels.Height > int.MaxValue / 4)
                throw new InvalidDataException($"{name} 图层为 {pixels.Width} × {pixels.Height}，超出单幅位图容量，请降低{name}显示倍率。");
    }

    public IEnumerable<int> HighDefinition() =>
        new[] { ImageMultiplier, KmzMultiplier }.Distinct().Where(x => x > 1).Order();

    public static string NativePath(string reference, int factor) =>
        factor == 1 ? reference : Path.ChangeExtension(reference, $"{factor}x.png");

    public OasisDisplayPixels ImagePixels(OasisMapGrid grid) => Pixels(grid, ImageMultiplier);
    public OasisDisplayPixels KmzPixels(OasisMapGrid grid) => Pixels(grid, KmzMultiplier);
    private static OasisDisplayPixels Pixels(OasisMapGrid grid, int factor) =>
        new(factor, checked(grid.Width * factor), checked(grid.Height * factor), grid.Cell / factor);
}

public sealed record OasisDisplayPixels(int Multiplier, int Width, int Height, double NominalMetresPerPixel);
