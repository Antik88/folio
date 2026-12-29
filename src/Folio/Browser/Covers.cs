using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Folio.Formats;
using Folio.Text;
using Folio.Tui;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace Folio.Browser;

/// <summary>An RGB image, 3 bytes per pixel.</summary>
public sealed class RgbImage
{
    /// <summary>The formats that folio reads. The package has no code for others, or to write these: build/pack.cs removes it.</summary>
    public static readonly Configuration Formats = Readers();
    static readonly DecoderOptions Options = new() { Configuration = Formats, MaxFrames = 1, SkipMetadata = true };

    static Configuration Readers()
    {
        var formats = new Configuration();
        void Add(IImageFormat format, IImageFormatDetector detector, IImageDecoder decoder)
        {
            formats.ImageFormatsManager.AddImageFormatDetector(detector);
            formats.ImageFormatsManager.SetDecoder(format, decoder);
        }
        Add(JpegFormat.Instance, new JpegImageFormatDetector(), JpegDecoder.Instance);
        Add(PngFormat.Instance, new PngImageFormatDetector(), PngDecoder.Instance);
        Add(GifFormat.Instance, new GifImageFormatDetector(), GifDecoder.Instance);
        Add(BmpFormat.Instance, new BmpImageFormatDetector(), BmpDecoder.Instance);
        Add(WebpFormat.Instance, new WebpImageFormatDetector(), WebpDecoder.Instance);
        return formats;
    }

    public readonly int Width, Height;
    public readonly byte[] Data;

    public RgbImage(int w, int h, byte[] data)
    {
        Width = w;
        Height = h;
        Data = data;
    }

    public int Pixel(int x, int y)
    {
        int i = (y * Width + x) * 3;
        return Style.Rgb(Data[i], Data[i + 1], Data[i + 2]);
    }

    /// <summary>The size without decoding, or null when this is not a picture we can read.</summary>
    public static (int W, int H)? SizeOf(byte[] bytes)
    {
        // the library reads a PNG to its end for the size, and refuses one that is cut off
        if (IsPng(bytes)) return bytes.Length < 24 ? null : (BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)));
        try
        {
            var info = Image.Identify(Options, bytes);
            return (info.Width, info.Height);
        }
        catch (Exception e) when (e is ImageFormatException or NotSupportedException) { return null; } // e.g. SVG
    }

    static bool IsPng(byte[] bytes) => bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);

    public static RgbImage? Decode(byte[] bytes)
    {
        try
        {
            // a file that is cut off still shows its first part
            using var image = IsPng(bytes)
                ? PngDecoder.Instance.Decode<Rgba32>(new PngDecoderOptions { GeneralOptions = Options, PngCrcChunkHandling = PngCrcChunkHandling.IgnoreAll }, new MemoryStream(bytes))
                : Image.Load<Rgba32>(Options, bytes);
            var data = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(data);
            var rgb = new byte[image.Width * image.Height * 3];
            for (int i = 0, j = 0; i < data.Length; i += 4, j += 3)
            {
                // flatten transparency onto white, like a page
                int a = data[i + 3];
                rgb[j] = (byte)((data[i] * a + 255 * (255 - a)) / 255);
                rgb[j + 1] = (byte)((data[i + 1] * a + 255 * (255 - a)) / 255);
                rgb[j + 2] = (byte)((data[i + 2] * a + 255 * (255 - a)) / 255);
            }
            return new RgbImage(image.Width, image.Height, rgb);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Area-average resize: good quality when shrinking, which is all covers need.</summary>
    public RgbImage Resize(int w, int h)
    {
        w = Math.Max(1, w);
        h = Math.Max(1, h);
        var outData = new byte[w * h * 3];
        double sx = (double)Width / w, sy = (double)Height / h;
        for (int y = 0; y < h; y++)
        {
            double y0 = y * sy, y1 = Math.Min(Height, (y + 1) * sy);
            for (int x = 0; x < w; x++)
            {
                double x0 = x * sx, x1 = Math.Min(Width, (x + 1) * sx);
                double r = 0, g = 0, b = 0, total = 0;
                for (int yy = (int)y0; yy < Math.Ceiling(y1); yy++)
                {
                    double wy = Math.Min(y1, yy + 1) - Math.Max(y0, yy);
                    if (wy <= 0) continue;
                    for (int xx = (int)x0; xx < Math.Ceiling(x1); xx++)
                    {
                        double wx = Math.Min(x1, xx + 1) - Math.Max(x0, xx);
                        if (wx <= 0) continue;
                        double wgt = wx * wy;
                        int i = (yy * Width + xx) * 3;
                        r += Data[i] * wgt;
                        g += Data[i + 1] * wgt;
                        b += Data[i + 2] * wgt;
                        total += wgt;
                    }
                }
                int o = (y * w + x) * 3;
                if (total > 0)
                {
                    outData[o] = (byte)Math.Round(r / total);
                    outData[o + 1] = (byte)Math.Round(g / total);
                    outData[o + 2] = (byte)Math.Round(b / total);
                }
            }
        }
        return new RgbImage(w, h, outData);
    }

    public RgbImage Thumbnail(int maxW, int maxH)
    {
        if (Width <= maxW && Height <= maxH) return this;
        double scale = Math.Min((double)maxW / Width, (double)maxH / Height);
        return Resize((int)Math.Round(Width * scale), (int)Math.Round(Height * scale));
    }

    // tiny cache format: "FLTH", u16 w, u16 h, deflated RGB
    public void Save(string path)
    {
        using var fs = File.Create(path);
        fs.Write("FLTH"u8);
        fs.Write(BitConverter.GetBytes((ushort)Width));
        fs.Write(BitConverter.GetBytes((ushort)Height));
        using var z = new DeflateStream(fs, CompressionLevel.Optimal);
        z.Write(Data);
    }

    public static RgbImage? Load(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[8];
            fs.ReadExactly(head);
            if (head[0] != 'F' || head[1] != 'L' || head[2] != 'T' || head[3] != 'H') return null;
            int w = BitConverter.ToUInt16(head[4..6]), h = BitConverter.ToUInt16(head[6..8]);
            var data = new byte[w * h * 3];
            using var z = new DeflateStream(fs, CompressionMode.Decompress);
            z.ReadExactly(data);
            return new RgbImage(w, h, data);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// Cover thumbnails: a disk cache plus a background extractor thread.
/// <see cref="Get"/> never blocks; <see cref="Poll"/> tells the UI to redraw.
/// </summary>
public sealed class CoverStore
{
    public static readonly object Loading = new();
    public static readonly object None = new();

    const int ThumbW = 160, ThumbH = 240;
    readonly string _dir;
    readonly object _lock = new();
    readonly LinkedList<string> _lru = new();
    readonly Dictionary<string, object> _mem = new(); // key → RgbImage | None
    readonly LinkedList<(string key, string path)> _queue = new();
    readonly HashSet<string> _queued = new();
    Thread? _thread;
    volatile bool _fresh;

    public CoverStore(string dir)
    {
        _dir = dir;
        Directory.CreateDirectory(dir);
    }

    (string png, string none) Files(string key)
    {
        var h = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..20].ToLowerInvariant();
        return (Path.Combine(_dir, h + ".thumb"), Path.Combine(_dir, h + ".none"));
    }

    object? FromDisk(string key, string path)
    {
        var (thumb, none) = Files(key);
        DateTime src;
        try { src = File.GetLastWriteTimeUtc(path); }
        catch (Exception) { return None; }
        if (File.Exists(thumb) && File.GetLastWriteTimeUtc(thumb) >= src)
            return (object?)RgbImage.Load(thumb) ?? null;
        if (File.Exists(none) && File.GetLastWriteTimeUtc(none) >= src) return None;
        return null;
    }

    void Remember(string key, object value)
    {
        lock (_lock)
        {
            if (_mem.ContainsKey(key)) _lru.Remove(key);
            _mem[key] = value;
            _lru.AddLast(key);
            while (_lru.Count > 64)
            {
                _mem.Remove(_lru.First!.Value);
                _lru.RemoveFirst();
            }
        }
    }

    /// <summary>RgbImage, <see cref="None"/> or <see cref="Loading"/>.</summary>
    public object Get(string key, string path)
    {
        lock (_lock)
            if (_mem.TryGetValue(key, out var v))
                return v;
        if (!File.Exists(path)) return None;
        var disk = FromDisk(key, path);
        if (disk != null)
        {
            Remember(key, disk);
            return disk;
        }
        Prefetch(key, path, urgent: true);
        return Loading;
    }

    public void Prefetch(string key, string path, bool urgent = false)
    {
        lock (_lock)
        {
            if (_mem.ContainsKey(key)) return;
            if (_queued.Contains(key))
            {
                if (urgent)
                {
                    var node = _queue.First;
                    while (node != null && node.Value.key != key) node = node.Next;
                    if (node != null) { _queue.Remove(node); _queue.AddFirst(node); }
                }
                return;
            }
        }
        if (!urgent && FromDisk(key, path) is { } cached)
        {
            Remember(key, cached);
            return;
        }
        lock (_lock)
        {
            _queued.Add(key);
            if (urgent) _queue.AddFirst((key, path)); else _queue.AddLast((key, path));
            if (_thread is not { IsAlive: true })
            {
                _thread = new Thread(Work) { IsBackground = true, Name = "folio-covers", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
            }
        }
    }

    /// <summary>Delete the cached cover. Waits for the extractor first, which may have the book's file open.</summary>
    public void Forget(string key)
    {
        lock (_lock)
            if (_queue.FirstOrDefault(x => x.key == key) is { key: not null } waiting)
            {
                _queue.Remove(waiting);
                _queued.Remove(key);
            }
        SpinWait.SpinUntil(() => { lock (_lock) return !_queued.Contains(key); }, 3000);
        lock (_lock)
            if (_mem.Remove(key)) _lru.Remove(key);
        var (thumb, none) = Files(key);
        try
        {
            File.Delete(thumb);
            File.Delete(none);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public bool Busy
    {
        get { lock (_lock) return _queued.Count > 0; }
    }

    public bool Poll()
    {
        if (!_fresh) return false;
        _fresh = false;
        return true;
    }

    void Work()
    {
        while (true)
        {
            string key, path;
            lock (_lock)
            {
                if (_queue.Count == 0) return;
                (key, path) = _queue.First!.Value;
                _queue.RemoveFirst();
            }
            object value = None;
            var (thumb, none) = Files(key);
            try
            {
                var data = Ebooks.ExtractCover(path);
                var img = data == null ? null : RgbImage.Decode(data);
                if (img != null)
                {
                    img = img.Thumbnail(ThumbW, ThumbH);
                    img.Save(thumb);
                    try { File.Delete(none); } catch (IOException) { }
                    value = img;
                }
            }
            catch (Exception)
            {
                value = None;
            }
            if (value == None)
            {
                try { File.WriteAllBytes(none, []); } catch (IOException) { }
            }
            Remember(key, value);
            lock (_lock) _queued.Remove(key);
            _fresh = true;
        }
    }
}

/// <summary>Draws covers into the screen with "▀" half blocks: two pixels per cell.</summary>
public static class CoverArt
{
    static readonly ConcurrentDictionary<(object ident, int w, int h), (string ch, int fg, int bg)[,]> Cache = new();

    /// <summary>Largest (cols, pixel rows) the image fits in, keeping its aspect.</summary>
    static (int w, int h) FitSize(int imgW, int imgH, int cols, int rows)
    {
        int pxH = rows * 2;
        int w = Math.Min(cols, Math.Max(1, (int)Math.Round(pxH * (double)imgW / imgH)));
        int h = Math.Min(pxH, Math.Max(2, (int)Math.Round(w * (double)imgH / imgW)));
        h -= h % 2;
        return (w, Math.Max(2, h));
    }

    public static void DrawImage(Screen scr, int y0, int x0, int cols, int rows, RgbImage img, object ident)
    {
        var cells = Cache.GetOrAdd((ident, cols, rows), _ =>
        {
            var (w, h) = FitSize(img.Width, img.Height, cols, rows);
            var small = img.Resize(w, h);
            var grid = new (string, int, int)[rows, cols];
            int padTop = (rows - h / 2) / 2, padLeft = (cols - w) / 2;
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                    grid[y, x] = (" ", -1, -1);
            for (int y = 0; y < h; y += 2)
                for (int x = 0; x < w; x++)
                    grid[padTop + y / 2, padLeft + x] = ("▀", small.Pixel(x, y), small.Pixel(x, y + 1));
            return grid;
        });
        if (Cache.Count > 64) Cache.Clear();
        Blit(scr, y0, x0, cells);
    }

    static void Blit(Screen scr, int y0, int x0, (string ch, int fg, int bg)[,] cells)
    {
        for (int y = 0; y < cells.GetLength(0); y++)
            for (int x = 0; x < cells.GetLength(1); x++)
            {
                var (ch, fg, bg) = cells[y, x];
                scr.PutPixel(y0 + y, x0 + x, ch, fg, bg);
            }
    }

    /// <summary>A plain cloth-bound "book" for books without a cover image.</summary>
    public static void DrawPlaceholder(Screen scr, int y0, int x0, int w, int h, string title, string? author)
    {
        double hue = Convert.ToInt32(Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(title)))[..4], 16) / (double)0xFFFF;
        int Hsv(double s, double v)
        {
            var (r, g, b) = HsvToRgb(hue, s, v);
            return Style.Rgb(r, g, b);
        }
        int cloth = Hsv(0.45, 0.42), spine = Hsv(0.5, 0.28), ink = Style.Rgb(240, 236, 226), faint = Hsv(0.25, 0.8);
        int inner = w - 4;
        var lines = new List<(string text, int fg)>();
        foreach (var l in TextWidth.Wrap(title, Math.Max(1, inner)).Take(Math.Max(1, h - 4))) lines.Add((l, ink));
        if (author != null && h >= 8)
        {
            lines.Add(("", ink));
            foreach (var l in TextWidth.Wrap(author, Math.Max(1, inner)).Take(2)) lines.Add((l, faint));
        }
        int start = Math.Max(1, (h - lines.Count) / 3);
        for (int y = 0; y < h; y++)
        {
            string text = "";
            int fg = ink;
            if (y >= start && y < start + lines.Count) (text, fg) = lines[y - start];
            string fitted = TextWidth.Fit(text, inner, pad: false);
            int pad = Math.Max(0, inner - TextWidth.Of(fitted));
            string body = new string(' ', pad / 2) + fitted + new string(' ', pad - pad / 2);
            if (h >= 6 && y == h - 2) { body = new string('─', inner); fg = faint; }
            scr.Put(y0 + y, x0, "  ", new Style(-1, spine));
            scr.Put(y0 + y, x0 + 2, " " + body + " ", new Style(fg, cloth));
        }
    }

    static (int, int, int) HsvToRgb(double h, double s, double v)
    {
        int i = (int)(h * 6) % 6;
        double f = h * 6 - Math.Floor(h * 6);
        double p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        var (r, g, b) = i switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        return ((int)Math.Round(r * 255), (int)Math.Round(g * 255), (int)Math.Round(b * 255));
    }
}
