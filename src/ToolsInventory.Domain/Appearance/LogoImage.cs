using System.Buffers.Binary;

namespace ToolsInventory.Domain.Appearance;

public enum LogoFormat
{
    Png,
    Jpeg,
}

/// <summary>
/// A logo accepted by signature and header only (SEC-09): PNG or JPEG, at most 1 MB and 4,000 pixels per side.
/// </summary>
public sealed class LogoImage
{
    public const int MaximumBytes = 1_048_576;
    public const int MaximumSide = 4_000;

    private LogoImage(LogoFormat format, int width, int height, ReadOnlyMemory<byte> content)
    {
        Format = format;
        Width = width;
        Height = height;
        Content = content;
    }

    public LogoFormat Format { get; }
    public int Width { get; }
    public int Height { get; }
    public ReadOnlyMemory<byte> Content { get; }

    public static LogoImage? TryRead(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length > MaximumBytes)
        {
            return null;
        }

        var (format, width, height) = ReadPng(content) ?? ReadJpeg(content) ?? default;
        return width is > 0 and <= MaximumSide && height is > 0 and <= MaximumSide
            ? new LogoImage(format, width, height, content)
            : null;
    }

    private static (LogoFormat, int, int)? ReadPng(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (data.Length < 33 || !data.StartsWith(signature) || !data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return null;
        }

        return (LogoFormat.Png,
            BinaryPrimitives.ReadInt32BigEndian(data[16..]),
            BinaryPrimitives.ReadInt32BigEndian(data[20..]));
    }

    private static (LogoFormat, int, int)? ReadJpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            return null;
        }

        var position = 2;
        while (position + 9 < data.Length)
        {
            if (data[position] != 0xFF)
            {
                return null;
            }

            var marker = data[position + 1];
            if (marker == 0xFF)
            {
                position++; // Fill byte.
                continue;
            }

            // Start-of-frame markers carry the size. C4, C8 and CC share the range but are not frames.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return (LogoFormat.Jpeg,
                    BinaryPrimitives.ReadUInt16BigEndian(data[(position + 7)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(data[(position + 5)..]));
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                position += 2; // Alone, without a length after it.
                continue;
            }

            // The image begins, or ends, before its size has been said; or a length that does not even count itself.
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]);
            if (marker is 0x00 or 0xD8 or 0xD9 or 0xDA || length < 2)
            {
                return null;
            }

            position += 2 + length;
        }

        return null;
    }
}
