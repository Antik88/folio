using Folio.Browser;
using Folio.Formats;
using Folio.Text;
using Folio.Tui;

namespace Folio.Reading;

/// <summary>
/// The images inside the text. Background workers read them (web images need a download);
/// until then, and when an image cannot be decoded, the reader shows its placeholder.
/// </summary>
public sealed class InlineImages : IDisposable
{
    const int MaxPixels = 50_000_000; // a larger one needs too much memory to decode
    // decoded images are kept at this size, enough for a wide terminal, and only this many
    static readonly int Thumb = Picture.Supported ? 1200 : 320, Keep = Picture.Supported ? 40 : 200;
    // ponytail: a usual cell size in pixels; the Windows console does not tell the real one
    static readonly (int W, int H) Cell = Picture.Supported ? (10, 21) : (1, 2);
    const int Workers = 4;            // one slow download does not hold up the others
    const int FirstWaitMs = 200, LayoutEveryMs = 500;

    readonly IEbook _book;
    readonly bool _web;
    readonly object _lock = new(), _decodeLock = new();
    readonly Dictionary<(int Chapter, string Src), (int W, int H)> _sizes = new(); // (0, 0): not known yet, or not a picture we can show
    readonly Dictionary<(int, string), RgbImage> _images = new();
    readonly Dictionary<(int, string), RgbImage> _scaled = new(); // as drawn; UI thread only
    readonly Dictionary<(int, string), Picture> _pictures = new(); // the same for real pixels
    readonly LinkedList<((int Chapter, string Src) Key, bool Sizing)> _queue = new();
    readonly HashSet<(int, string)> _decoding = new();
    int _workers, _sizing;
    bool _newSizes, _newImages, _stopped;
    long _lastLayout;

    public InlineImages(IEbook book)
    {
        _book = book;
        _web = Ebooks.IsUrl(book.Path);
    }

    /// <summary>Largest size in cells that keeps the aspect ratio and does not enlarge the image.</summary>
    public static (int Cols, int Rows) Fit(int w, int h, int maxCols, int maxRows, int cellW = 1, int cellH = 2)
    {
        if (w <= 0 || h <= 0) return default;
        double scale = Math.Min(1, Math.Min((double)maxCols * cellW / w, (double)maxRows * cellH / h));
        return (Math.Max(1, (int)Math.Round(w * scale / cellW)), Math.Max(1, (int)Math.Round(h * scale / cellH)));
    }

    /// <summary>Size in cells with the frame, or (0, 0) when there is only a placeholder to show.</summary>
    public (int Cols, int Rows) Cells(int chapter, string src, int maxCols, int maxRows)
    {
        lock (_lock)
            return _sizes.TryGetValue((chapter, src), out var s) && s.W > 0 && Fit(s.W, s.H, maxCols - 2, maxRows - 2, Cell.W, Cell.H) is var (c, r)
                ? (c + 2, r + 2) : default;
    }

    /// <summary>Find the image sizes of these chapters. Waits a moment for new ones: those of a local book are mostly ready by then.</summary>
    public void Request(IEnumerable<(int Chapter, Document Doc)> chapters)
    {
        lock (_lock)
        {
            bool added = false;
            foreach (var (chapter, doc) in chapters)
                foreach (var b in doc.Blocks)
                    if (b is { Kind: BlockKind.Image, ImageSrc: { } src } && _sizes.TryAdd((chapter, src), default))
                    {
                        _queue.AddLast(((chapter, src), true));
                        _sizing++;
                        added = true;
                    }
            if (!added) return;
            StartWorkers();
            long until = Environment.TickCount64 + FirstWaitMs;
            while (_sizing > 0 && until - Environment.TickCount64 is > 0 and var left) Monitor.Wait(_lock, (int)left);
            _newSizes = false; // the caller lays out now
            _lastLayout = Environment.TickCount64;
        }
    }

    bool LayoutDue => _newSizes && (_sizing == 0 || Environment.TickCount64 - _lastLayout > LayoutEveryMs);

    /// <summary>There is something new to draw.</summary>
    public bool Ready
    {
        get { lock (_lock) return _newImages || LayoutDue; }
    }

    /// <summary>Accept what is new. True when sizes changed, so the text needs a new layout.</summary>
    public bool Take()
    {
        lock (_lock)
        {
            _newImages = false;
            if (!LayoutDue) return false;
            _newSizes = false;
            _lastLayout = Environment.TickCount64;
            return true;
        }
    }

    static readonly Style FrameStyle = new(Attr: Attr.Dim);

    /// <summary>Draw one row of an image with its frame; false while it is not decoded yet.</summary>
    public bool DrawRow(Screen scr, int y, int x, Line line)
    {
        var key = (line.Chapter, line.ImageSrc!);
        var (w, rows, row) = (line.ImageCells.Cols - 2, line.ImageCells.Rows - 2, line.ImageRow - 1); // inside the frame
        RgbImage? img = null;
        Picture? pic = null;
        bool ready = Picture.Supported
            ? _pictures.TryGetValue(key, out pic) && pic.Cols == w && pic.Rows == rows
            : _scaled.TryGetValue(key, out img) && img.Width == w && img.Height == rows * 2;
        if (!ready)
        {
            RgbImage? full;
            lock (_lock)
                if (!_images.TryGetValue(key, out full))
                {
                    if (_decoding.Add(key))
                    {
                        _queue.AddFirst((key, false)); // on the screen: before the others
                        StartWorkers();
                    }
                    return false;
                }
            if (Picture.Supported)
            {
                if (_pictures.Count >= Keep) _pictures.Clear();
                _pictures[key] = pic = new Picture(full, w, rows);
            }
            else
            {
                if (_scaled.Count >= Keep) _scaled.Clear();
                _scaled[key] = img = full.Resize(w, rows * 2);
            }
        }
        if (row < 0 || row == rows)
        {
            scr.Put(y, x, (row < 0 ? "┌" : "└") + new string('─', w) + (row < 0 ? "┐" : "┘"), FrameStyle);
            return true;
        }
        scr.Put(y, x, "│", FrameStyle);
        scr.Put(y, x + w + 1, "│", FrameStyle);
        if (pic != null) scr.PutPicture(y, x + 1, pic, row);
        else
            for (int i = 0; i < w; i++) scr.PutPixel(y, x + 1 + i, "▀", img!.Pixel(i, 2 * row), img.Pixel(i, 2 * row + 1));
        return true;
    }

    void StartWorkers()
    {
        for (; !_stopped && _workers < Math.Min(Workers, _queue.Count); _workers++) Task.Run(Work);
    }

    void Work()
    {
        while (true)
        {
            (int Chapter, string Src) key;
            bool sizing;
            lock (_lock)
            {
                if (_queue.First is not { } first)
                {
                    _workers--;
                    return;
                }
                (key, sizing) = first.Value;
                _queue.RemoveFirst();
            }
            var (size, img) = Load(key.Chapter, key.Src, decode: !sizing || _web); // do not download twice
            lock (_lock)
            {
                if (sizing) _sizing--;
                else _decoding.Remove(key);
                if (_sizes[key] != size)
                {
                    _sizes[key] = size;
                    _newSizes = true;
                }
                if (img != null)
                {
                    if (_images.Count >= Keep) _images.Clear();
                    _images[key] = img;
                    _newImages = true;
                }
                Monitor.PulseAll(_lock);
            }
        }
    }

    ((int W, int H) Size, RgbImage? Image) Load(int chapter, string src, bool decode)
    {
        try
        {
            if (_book.GetImage(chapter, src) is not { } file) return default;
            if (RgbImage.SizeOf(file.Data) is not { } size || (long)size.W * size.H > MaxPixels) return default;
            if (!decode) return (size, null);
            lock (_decodeLock) // one at a time: a large image takes hundreds of MB
                return RgbImage.Decode(file.Data)?.Thumbnail(Thumb, Thumb) is { } img ? (size, img) : default;
        }
        catch (Exception)
        {
            return default; // missing, no connection, or not a picture
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stopped = true;
            _queue.Clear();
        }
    }
}
