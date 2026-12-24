using SkiaSharp;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>
/// Pictures of how pages and documents must look (brief §10), in tests/References. After a wanted change of the look, run the test with
/// TI_REFERENCES=write, look at the new pictures, and commit them.
/// </summary>
internal static class References
{
    /// <summary>Each point of a reference is the average of a square: the same letters are drawn in slightly different ways by each system.</summary>
    private const int Square = 8;

    /// <summary>How far a colour may be, from 0 to 255, before that square counts as different.</summary>
    private const int Tolerance = 8;

    /// <summary>The squares of a page that may be different, out of 1. The references are made on Windows.</summary>
    public static double AllowedOnPages { get; } = OperatingSystem.IsWindows() ? 0.02 : 0.05;

    /// <summary>Less on paper, that has its own fonts and little colour.</summary>
    public const double AllowedOnPaper = 0.01;

    public static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "ToolsInventory.slnx")))
        {
            directory = directory.Parent;
        }

        return directory.FullName;
    }

    /// <returns>What is wrong, or null.</returns>
    public static async Task<string?> CompareAsync(string name, SKBitmap reduced, double allowed)
    {
        var token = TestContext.Current.CancellationToken;
        var file = Path.Combine(RepositoryRoot(), "tests", "References", name + ".png");
        if (Environment.GetEnvironmentVariable("TI_REFERENCES") == "write")
        {
            await File.WriteAllBytesAsync(file, reduced.Encode(SKEncodedImageFormat.Png, 100).ToArray(), token);
        }

        using var reference = SKBitmap.Decode(file);
        var different = Difference(reference, reduced);
        TestContext.Current.TestOutputHelper!.WriteLine($"{name} {different:P2}");
        if (different <= allowed)
        {
            return null;
        }

        var seen = Path.Combine(AppContext.BaseDirectory, $"seen-{name}.png");
        await File.WriteAllBytesAsync(seen, reduced.Encode(SKEncodedImageFormat.Png, 100).ToArray(), token);
        return $"{name}: {different:P1} is different. What has been seen is in {seen}";
    }

    public static SKBitmap Reduce(SKBitmap whole)
    {
        var pixels = whole.Pixels;
        var small = new SKBitmap(whole.Width / Square, whole.Height / Square, SKColorType.Rgba8888, SKAlphaType.Opaque);
        for (var y = 0; y < small.Height; y++)
        {
            for (var x = 0; x < small.Width; x++)
            {
                var (red, green, blue) = (0, 0, 0);
                for (var i = 0; i < Square * Square; i++)
                {
                    var color = pixels[(((y * Square) + (i / Square)) * whole.Width) + (x * Square) + (i % Square)];
                    (red, green, blue) = (red + color.Red, green + color.Green, blue + color.Blue);
                }

                small.SetPixel(x, y, new SKColor((byte)(red / Square / Square), (byte)(green / Square / Square), (byte)(blue / Square / Square)));
            }
        }

        return small;
    }

    /// <returns>The share of the squares whose colour is not the same, out of 1.</returns>
    public static double Difference(SKBitmap one, SKBitmap other)
    {
        Assert.Equal((one.Width, one.Height), (other.Width, other.Height));
        return one.Pixels.Zip(other.Pixels).Count(p =>
            Math.Max(Math.Abs(p.First.Red - p.Second.Red), Math.Max(Math.Abs(p.First.Green - p.Second.Green), Math.Abs(p.First.Blue - p.Second.Blue))) > Tolerance)
            / (double)(one.Width * one.Height);
    }
}
