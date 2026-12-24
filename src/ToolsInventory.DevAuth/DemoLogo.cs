using SkiaSharp;
using ToolsInventory.Infrastructure.Export;

namespace ToolsInventory.DevAuth;

/// <summary>The logo of a company that does not exist: the dial of a gauge and a name.</summary>
internal static class DemoLogo
{
    public const string Company = "Officine Esempio";
    private static readonly SKColor Ink = SKColor.Parse("#1D3B53");
    private static readonly SKColor Light = SKColor.Parse("#E9EEF2");
    private static readonly SKColor Mark = SKColor.Parse("#D9762B");

    public static byte[] Draw(bool dark)
    {
        using var surface = SKSurface.Create(new SKImageInfo(720, 160, SKColorType.Rgba8888, SKAlphaType.Premul));
        var ink = dark ? Light : Ink;
        Dial(surface.Canvas, 80, 80, 68, ink);
        using var face = SKTypeface.FromStream(EmbeddedFonts.Open("SourceSans3-Bold.ttf"));
        using var font = new SKFont(face, 68);
        using var paint = new SKPaint { Color = ink, IsAntialias = true };
        surface.Canvas.DrawText(Company, 176, 104, SKTextAlign.Left, font, paint);
        return Encode(surface);
    }

    public static byte[] DrawIcon()
    {
        using var surface = SKSurface.Create(new SKImageInfo(256, 256, SKColorType.Rgba8888, SKAlphaType.Premul));
        Dial(surface.Canvas, 128, 128, 112, Ink);
        return Encode(surface);
    }

    private static void Dial(SKCanvas canvas, float x, float y, float radius, SKColor ink)
    {
        using var line = new SKPaint { Color = ink, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = radius / 8, StrokeCap = SKStrokeCap.Round };
        using var hand = new SKPaint { Color = Mark, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = radius / 7, StrokeCap = SKStrokeCap.Round };
        using var hub = new SKPaint { Color = ink, IsAntialias = true };
        canvas.DrawCircle(x, y, radius, line);
        for (var tick = 0; tick < 9; tick++)
        {
            var angle = (-225 + (tick * 33.75f)) * MathF.PI / 180;
            canvas.DrawLine(x + (MathF.Cos(angle) * radius * 0.68f), y + (MathF.Sin(angle) * radius * 0.68f), x + (MathF.Cos(angle) * radius * 0.8f), y + (MathF.Sin(angle) * radius * 0.8f), line);
        }

        var at = -50 * MathF.PI / 180;
        canvas.DrawLine(x, y, x + (MathF.Cos(at) * radius * 0.58f), y + (MathF.Sin(at) * radius * 0.58f), hand);
        canvas.DrawCircle(x, y, radius / 7, hub);
    }

    private static byte[] Encode(SKSurface surface)
    {
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
