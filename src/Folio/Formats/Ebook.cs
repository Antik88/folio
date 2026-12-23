using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Folio.Text;

namespace Folio.Formats;

public interface IEbook : IDisposable
{
    /// <summary>Absolute file path or URL.</summary>
    string Path { get; }
    BookMeta Meta { get; }
    int ChapterCount { get; }
    IReadOnlyList<TocEntry> Toc { get; }

    /// <summary>Parse one chapter. Must be safe to call from a background thread.</summary>
    Document LoadChapter(int index);

    /// <summary>Image referenced from chapter <paramref name="chapter"/> as <paramref name="src"/>.</summary>
    (string Name, byte[] Data)? GetImage(int chapter, string src);

    byte[]? GetCover();
}

public static partial class Ebooks
{
    public static readonly string[] Extensions = [".epub", ".epub3", ".fb2", ".fb2.zip", ".mobi", ".azw", ".azw3",
        ".pdf", ".docx", ".doc", ".md", ".markdown", ".txt"];

    public static string SupportedList => string.Join(", ", Extensions.Select(e => e[1..]));

    public static bool IsUrl(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    public static bool IsSupported(string path)
    {
        var low = path.ToLowerInvariant();
        foreach (var e in Extensions)
            if (low.EndsWith(e, StringComparison.Ordinal)) return true;
        return false;
    }

    public static string FormatOf(string path)
    {
        if (IsUrl(path)) return "URL";
        var low = path.ToLowerInvariant();
        if (low.EndsWith(".fb2.zip")) return "FB2.ZIP";
        return System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
    }

    /// <summary>Open a book (does all the heavy lifting). Throws <see cref="BookException"/>.</summary>
    public static IEbook Open(string path)
    {
        try
        {
            if (IsUrl(path)) return UrlBook.Open(path);
            var low = path.ToLowerInvariant();
            if (low.EndsWith(".epub") || low.EndsWith(".epub3")) return new EpubBook(path);
            if (low.EndsWith(".fb2") || low.EndsWith(".fb2.zip")) return new Fb2Book(path);
            if (low.EndsWith(".mobi") || low.EndsWith(".azw") || low.EndsWith(".azw3")) return new MobiBook(path);
            if (low.EndsWith(".pdf")) return new PdfBook(path);
            if (IsSupported(low)) return new TextBook(path);
        }
        catch (BookException) { throw; }
        catch (Exception e) when (e is IOException or InvalidDataException or XmlException or UnauthorizedAccessException
                                      or NotSupportedException or FormatException or HttpRequestException or TaskCanceledException
                                      or KeyNotFoundException or NullReferenceException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new BookException("Badly-structured ebook: " + e.Message, e);
        }
        throw new BookException($"Format not supported (supported: {SupportedList}, URL)");
    }

    /// <summary>(title, author) without parsing the whole book; (null, null) when unreadable.</summary>
    public static (string? Title, string? Author) ReadMetadata(string path)
    {
        try
        {
            var low = path.ToLowerInvariant();
            BookMeta? meta = null;
            if (low.EndsWith(".epub") || low.EndsWith(".epub3")) meta = EpubBook.ReadMeta(path);
            else if (low.EndsWith(".fb2") || low.EndsWith(".fb2.zip")) meta = Fb2Book.ReadMeta(path);
            else if (low.EndsWith(".mobi") || low.EndsWith(".azw") || low.EndsWith(".azw3")) meta = Mobi.MobiDocument.Load(path).Meta;
            else if (low.EndsWith(".pdf")) meta = PdfBook.ReadMeta(path);
            else if (IsSupported(low) && !low.EndsWith(".txt")) meta = new TextBook(path).Meta;
            if (meta == null) return (null, null);
            return (Clean(meta.Title), Clean(meta.Creator));
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    /// <summary>Cover image bytes, or null.</summary>
    public static byte[]? ExtractCover(string path)
    {
        try
        {
            var low = path.ToLowerInvariant();
            if (low.EndsWith(".epub") || low.EndsWith(".epub3")) return EpubBook.ReadCover(path);
            if (low.EndsWith(".fb2") || low.EndsWith(".fb2.zip")) return Fb2Book.ReadCover(path);
            if (low.EndsWith(".mobi") || low.EndsWith(".azw") || low.EndsWith(".azw3")) return Mobi.MobiDocument.Load(path).Cover;
        }
        catch (Exception)
        {
        }
        return null;
    }

    static string? Clean(string? s)
    {
        if (s == null) return null;
        s = WhitespaceRx().Replace(s, " ").Trim();
        return s.Length == 0 ? null : s;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRx();

    // ------------------------------------------------------------- XML helpers
    static Ebooks() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static readonly XmlReaderSettings XmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        CheckCharacters = false,
    };

    internal static XDocument LoadXml(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var reader = XmlReader.Create(ms, XmlSettings);
        return XDocument.Load(reader);
    }

    internal static XDocument LoadXml(Stream s)
    {
        using var reader = XmlReader.Create(s, XmlSettings);
        return XDocument.Load(reader);
    }

    /// <summary>Decode HTML/XML bytes honouring a BOM, the HTTP charset, the XML declaration or a meta charset; UTF-8 otherwise.</summary>
    internal static string DecodeMarkup(byte[] data, string? httpCharset = null)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        if (!string.IsNullOrWhiteSpace(httpCharset))
        {
            try { return Encoding.GetEncoding(httpCharset.Trim(' ', '"', '\'')).GetString(data); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) { }
        }
        var head = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 1024));
        var m = CharsetRx().Match(head);
        if (m.Success)
        {
            try
            {
                var enc = Encoding.GetEncoding(m.Groups[1].Value.Trim());
                if (enc.CodePage != Encoding.UTF8.CodePage) return enc.GetString(data);
            }
            catch (ArgumentException) { }
        }
        return Encoding.UTF8.GetString(data);
    }

    [GeneratedRegex(@"(?:encoding|charset)\s*=\s*[""']?([A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CharsetRx();

    internal static string ImageName(string src, byte[] data)
    {
        string name = System.IO.Path.GetFileName(src.Split('#', '?')[0]);
        if (System.IO.Path.HasExtension(name)) return name;
        string ext = data.Length > 4 && data[0] == 0x89 && data[1] == (byte)'P' ? ".png"
            : data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 ? ".jpg"
            : data.Length > 3 && data[0] == (byte)'G' && data[1] == (byte)'I' ? ".gif"
            : data.Length > 2 && data[0] == (byte)'<' ? ".svg"
            : ".img";
        return (name.Length > 0 ? name : "image") + ext;
    }
}

public sealed class BookException : Exception
{
    public BookException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Base for formats whose chapters are HTML.</summary>
public abstract class HtmlEbook : IEbook
{
    public string Path { get; protected init; } = "";
    public BookMeta Meta { get; protected set; } = new();
    public abstract int ChapterCount { get; }
    public IReadOnlyList<TocEntry> Toc { get; protected set; } = [];

    protected abstract string ChapterHtml(int index);

    public virtual Document LoadChapter(int index) => HtmlToDocument.Parse(ChapterHtml(index));
    public abstract (string Name, byte[] Data)? GetImage(int chapter, string src);
    public abstract byte[]? GetCover();
    public virtual void Dispose() { }
}

/// <summary>MOBI / AZW / AZW3 through <see cref="Mobi.MobiDocument"/>.</summary>
public sealed class MobiBook : HtmlEbook
{
    readonly Mobi.MobiDocument _doc;

    public MobiBook(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        _doc = Mobi.MobiDocument.Load(Path);
        Meta = _doc.Meta;
        Toc = _doc.Toc;
    }

    public override int ChapterCount => _doc.Chapters.Count;
    protected override string ChapterHtml(int index) => _doc.Chapters[index];

    public override (string Name, byte[] Data)? GetImage(int chapter, string src)
    {
        var data = _doc.GetImage(src);
        return data == null ? null : (Ebooks.ImageName(src, data), data);
    }

    public override byte[]? GetCover() => _doc.Cover;
}
