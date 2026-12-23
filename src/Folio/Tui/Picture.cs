using System.Runtime.InteropServices;
using Folio.Browser;
using SkiaSharp;

namespace Folio.Tui;

/// <summary>
/// An image that the terminal draws with real pixels (the iTerm2 image protocol).
/// It is sent in pieces one row high, so it scrolls and can be covered like text.
/// </summary>
public sealed class Picture(RgbImage img, int cols, int rows)
{
    // ponytail: only WezTerm, the terminal this is tested in; Sixel would add Windows Terminal, foot and others
    /// <summary>Other terminals started from WezTerm inherit TERM_PROGRAM, but have a mark of their own.</summary>
    public static readonly bool Supported = Environment.GetEnvironmentVariable("TERM_PROGRAM") == "WezTerm"
        && Environment.GetEnvironmentVariable("WT_SESSION") == null && Environment.GetEnvironmentVariable("TMUX") == null;

    readonly Dictionary<(int, int, int), string> _codes = new();

    public int Cols => cols;
    public int Rows => rows;
    /// <summary>The colour under the picture.</summary>
    public int Color { get; } = img.Resize(1, 1).Pixel(0, 0);

    /// <summary>The escape code for <paramref name="width"/> cells of one row, from column <paramref name="col"/>.</summary>
    public string Code(int row, int col, int width)
    {
        if (_codes.TryGetValue((row, col, width), out var code)) return code;
        int x0 = img.Width * col / cols, x1 = Math.Max(x0 + 1, img.Width * (col + width) / cols);
        int y0 = img.Height * row / rows, y1 = Math.Max(y0 + 1, img.Height * (row + 1) / rows);
        using var bmp = new SKBitmap(x1 - x0, y1 - y0, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var px = new byte[bmp.ByteCount];
        for (int y = y0, o = 0; y < y1; y++)
            for (int i = (y * img.Width + x0) * 3, end = i + (x1 - x0) * 3; i < end; i += 3, o += 4)
                (px[o], px[o + 1], px[o + 2], px[o + 3]) = (img.Data[i], img.Data[i + 1], img.Data[i + 2], 255);
        Marshal.Copy(px, 0, bmp.GetPixels(), px.Length);
        // PNG is smaller for drawings, JPEG for photos
        using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
        using var jpg = bmp.Encode(SKEncodedImageFormat.Jpeg, 92);
        var data = (png.Size <= jpg.Size ? png : jpg).ToArray();
        return _codes[(row, col, width)] =
            $"\x1b]1337;File=inline=1;size={data.Length};width={width};height=1;preserveAspectRatio=0;doNotMoveCursor=1:{Convert.ToBase64String(data)}\a";
    }
}
