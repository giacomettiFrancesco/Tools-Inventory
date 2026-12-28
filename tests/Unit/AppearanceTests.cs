using ToolsInventory.Domain.Appearance;
using Xunit;

namespace ToolsInventory.Tests.Unit;

public class AppearanceTests
{
    private static readonly string[] Extremes = ["#000000", "#FFFFFF", "#FFFF00", "#00FFFF", "#0000FF", "#FF0000", "#808080", "#1B1F24", "#777777"];

    [Fact]
    [Trait("Req", "FR-068")]
    public void Any_choice_of_colours_stays_readable_in_both_themes()
    {
        // 20 palettes are required. These are 500 random ones, plus the combinations of extreme colours.
#pragma warning disable CA5394 // Reproducible on purpose.
        var random = new Random(68);
        var palettes = Enumerable.Range(0, 500).Select(_ => (Any(), Any(), Any())).ToList();
        RgbColor Any() => new((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
#pragma warning restore CA5394
        var extremes = Extremes.Select(RgbColor.Parse).ToList();
        palettes.AddRange(from a in extremes from b in extremes from c in extremes select (a, b, c));

        foreach (var (primary, accent, header) in palettes)
        {
            foreach (var theme in (ThemePalette[])[ThemePalette.Light(primary, accent, header), ThemePalette.Dark(primary, accent, header)])
            {
                Assert.All(theme.Pairs, p => Assert.True(
                    p.Text.ContrastWith(p.Background) >= p.Minimum,
                    $"{p.Name}: {p.Text} on {p.Background} is {p.Text.ContrastWith(p.Background):0.00}, from {primary} {accent} {header}."));
            }
        }
    }

    [Fact]
    [Trait("Req", "FR-068")]
    public void A_colour_that_is_already_readable_is_used_as_it_is()
    {
        var blue = RgbColor.Parse("#2F5D8C");
        var light = ThemePalette.Light(blue, RgbColor.Parse("#6B7F93"), RgbColor.White);
        Assert.Equal(blue, light.Primary);
        Assert.Equal(blue, light.Link);
        Assert.Equal(RgbColor.White, light.Header);
        // Yellow cannot be read on white: it is darkened, and it stays yellow.
        var yellow = ThemePalette.Light(RgbColor.Parse("#FFE600"), blue, RgbColor.White).Link;
        Assert.NotEqual(RgbColor.Parse("#FFE600"), yellow);
        Assert.True(yellow.R > yellow.B + 50 && yellow.G > yellow.B + 50);
    }

    [Fact]
    [Trait("Req", "FR-068")]
    public void The_colours_of_the_statuses_cannot_be_changed()
    {
        var one = ThemePalette.Light(RgbColor.Black, RgbColor.Black, RgbColor.Black);
        var two = ThemePalette.Light(RgbColor.White, RgbColor.Parse("#FF00FF"), RgbColor.White);
        Assert.Equal((one.Good, one.Warning, one.Danger, one.Neutral), (two.Good, two.Warning, two.Danger, two.Neutral));
    }

    [Theory]
    [Trait("Req", "SEC-19")]
    [InlineData("red")]
    [InlineData("#FFF")]
    [InlineData("#12345G")]
    [InlineData("#1234567")]
    [InlineData("#123456;background:url(x)")]
    [InlineData("red;background:url(//example.invalid)")]
    [InlineData("#+12345")]
    [InlineData("＃123456")]
    [InlineData("")]
    [InlineData(null)]
    public void Only_colours_in_one_exact_form_are_accepted(string? text)
    {
        Assert.False(RgbColor.TryParse(text, out _));
        Assert.Contains(nameof(AppearanceValues.PrimaryColor), new AppearanceValues { PrimaryColor = text! }.Clean().Problems().Keys);
    }

    [Fact]
    [Trait("Req", "FR-068")]
    public void Values_outside_their_limits_are_reported_field_by_field()
    {
        Assert.Empty(new AppearanceValues().Problems());
        var wrong = new AppearanceValues
        {
            AppName = new string('x', 41),
            CompanyName = new string('x', 81),
            FooterText = "due\nrighe",
            Font = (FontChoice)9,
            DefaultTheme = 0,
        };
        Assert.Equal(["AppName", "CompanyName", "DefaultTheme", "Font", "FooterText"], wrong.Problems().Keys.Order(StringComparer.Ordinal));
        Assert.Contains("AppName", new AppearanceValues { AppName = "   " }.Clean().Problems().Keys);
    }

    [Theory]
    [InlineData("#000000", "#FFFFFF", 21)]
    [InlineData("#777777", "#FFFFFF", 4.48)]
    [InlineData("#FFFFFF", "#FFFFFF", 1)]
    [Trait("Req", "FR-068")]
    public void Contrast_follows_the_definition_of_wcag(string a, string b, double expected) =>
        Assert.Equal(expected, RgbColor.Parse(a).ContrastWith(RgbColor.Parse(b)), 2);

    [Fact]
    [Trait("Req", "SEC-09")]
    public void Only_real_png_and_jpeg_images_are_accepted()
    {
        var png = LogoImage.TryRead(Png(480, 160));
        Assert.Equal((LogoFormat.Png, 480, 160), (png!.Format, png.Width, png.Height));
        // Fill bytes, a segment to skip, a table that is not a frame, then the frame with the size.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xFF, 0xC4, 0, 3, 0, 0xFF, 0xC2, 0, 17, 8, 0, 50, 0, 100, 3, 0, 0, 0];
        var read = LogoImage.TryRead(jpeg);
        Assert.Equal((LogoFormat.Jpeg, 100, 50), (read!.Format, read.Width, read.Height));

        // Two markers that stand alone, without a length, before the frame.
        Assert.Equal((100, 50), LogoImage.TryRead([0xFF, 0xD8, 0xFF, 0x01, 0xFF, 0xD0, 0xFF, 0xC0, 0, 17, 8, 0, 50, 0, 100, 3, 0, 0, 0]) is { } alone ? (alone.Width, alone.Height) : default);

        Assert.All((byte[][])
        [
            // The data begins, or the image ends, before its size; a length that does not count itself.
            [0xFF, 0xD8, 0xFF, 0xDA, 0, 4, 0, 0, 0xFF, 0xC0, 0, 17, 8, 0, 50, 0, 100, 3, 0, 0, 0], [0xFF, 0xD8, 0xFF, 0xD9, 0xFF, 0xC0, 0, 17, 8, 0, 50, 0, 100, 3, 0, 0, 0],
            [0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0xFF, 0xC0, 0, 17, 8, 0, 50, 0, 100, 3, 0, 0, 0],
            [], [0xFF, 0xD8], "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), "GIF89a"u8.ToArray(), Png(480, 160)[..20],
            [0xFF, 0xD8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [0xFF, 0xD8, 0xFF, 0xE0, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0],
            Png(0, 10), Png(4_001, 10), Png(10, 4_001), Png(-1, 10), [.. Png(10, 10), .. new byte[LogoImage.MaximumBytes]],
        ], content => Assert.Null(LogoImage.TryRead(content)));
    }

    private static byte[] Png(int width, int height)
    {
        var data = new byte[33];
        byte[] start = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];
        start.CopyTo(data, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), height);
        return data;
    }
}
