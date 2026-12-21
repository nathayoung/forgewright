using System.Buffers.Binary;
using System.IO.Compression;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Widgets;

/// <summary>
/// A small see-through picture of rounded shapes, saved as PNG. Enough for the widget's color bars and progress
/// lines without adding an image library to Moth.
/// </summary>
public sealed class TinyPng(int width, int height)
{
    private readonly byte[] _pixels = new byte[width * height * 4]; // RGBA

    /// <summary>Paints a rectangle with rounded corners and smooth edges over what is there.</summary>
    public TinyPng Fill(double x, double y, double w, double h, double radius, string hex, double opacity = 1)
    {
        var color = AccountColors.FromHex(hex);
        radius = Math.Min(radius, Math.Min(w, h) / 2);
        for (var py = 0; py < height; py++)
        {
            for (var px = 0; px < width; px++)
            {
                // How far the pixel's center is outside the shape (negative: inside).
                var dx = Math.Abs(px + 0.5 - (x + w / 2)) - w / 2 + radius;
                var dy = Math.Abs(py + 0.5 - (y + h / 2)) - h / 2 + radius;
                var distance = Math.Sqrt(Math.Pow(Math.Max(dx, 0), 2) + Math.Pow(Math.Max(dy, 0), 2))
                    + Math.Min(Math.Max(dx, dy), 0) - radius;
                Blend((py * width + px) * 4, color, Math.Clamp(0.5 - distance, 0, 1) * opacity);
            }
        }
        return this;
    }

    private void Blend(int at, AccountColor color, double alpha)
    {
        if (alpha <= 0) return;
        var under = _pixels[at + 3] / 255.0 * (1 - alpha);
        var total = alpha + under;
        byte Mix(byte over, byte below) => (byte)Math.Round((over * alpha + below * under) / total);
        _pixels[at] = Mix(color.R, _pixels[at]);
        _pixels[at + 1] = Mix(color.G, _pixels[at + 1]);
        _pixels[at + 2] = Mix(color.B, _pixels[at + 2]);
        _pixels[at + 3] = (byte)Math.Round(total * 255);
    }

    public string ToDataUri() => DataUri(ToPng());

    public static string DataUri(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    public byte[] ToPng()
    {
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bits per channel
        header[9] = 6; // RGBA
        WriteChunk(png, "IHDR"u8, header);

        using var data = new MemoryStream();
        using (var zip = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var row = 0; row < height; row++)
            {
                zip.WriteByte(0); // no filter
                zip.Write(_pixels, row * width * 4, width * 4);
            }
        }
        WriteChunk(png, "IDAT"u8, data.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(type);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(0xFFFFFFFF, type), data));
        png.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return crc;
    }
}
