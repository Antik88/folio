using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Folio.Reading;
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

/// <summary>The reader in an add-on, see <see cref="Libraries.AddOn"/>. Its class is Folio.AddOn.</summary>
public interface IAddOn
{
    /// <param name="converted">What a converter made from the file, or null.</param>
    IEbook Open(string path, byte[]? converted = null);
    BookMeta? ReadMeta(string path);
}

/// <summary>The add-on opds: a list of an OPDS catalog in the terminal.</summary>
public interface ICatalog
{
    /// <param name="args">An address of a catalog, words to search for, both or nothing.</param>
    /// <param name="folder">Where the books go.</param>
    /// <param name="added">Gets the path of each downloaded book.</param>
    int Run(string[] args, string folder, TextReader input, TextWriter output, Action<string> added);
}

public static class Ebooks
{
    /// <summary>One kind of file. Meta and Cover read only what the library needs; without them it shows the file name.</summary>
    sealed record Format(string[] Extensions, Func<string, IEbook> Open, Func<string, BookMeta?>? Meta = null, Func<string, byte[]?>? Cover = null);

    static readonly Format[] Formats =
    [
        new([".epub", ".epub3"], p => new EpubBook(p), EpubBook.ReadMeta, EpubBook.ReadCover),
        new([".fb2", ".fb2.zip"], p => new Fb2Book(p), Fb2Book.ReadMeta, Fb2Book.ReadCover),
        new([".mobi", ".azw", ".azw3"], p => new MobiBook(p), p => Mobi.MobiDocument.Load(p).Meta, p => Mobi.MobiDocument.Load(p).Cover),
        InAddOn("pdf", ".pdf"),
        InAddOn("docs", ".docx", ".doc"),
        InAddOn("md", ".md", ".markdown"),
        InAddOn("web", ".html", ".htm"),
        new([".txt"], p => Libraries.AddOn("docs").Open(p)),
    ];

    static Format InAddOn(string name, params string[] extensions) =>
        new(extensions, p => Libraries.AddOn(name).Open(p), p => Libraries.AddOn(name).ReadMeta(p));

    /// <summary>File type → a command that prints the file as HTML or text (config.json). It wins over folio's own reader.</summary>
    public static Dictionary<string, string> Converters { get; set; } = new();

    static bool HasExt(string path, string ext) => path.EndsWith("." + ext.TrimStart('.'), StringComparison.OrdinalIgnoreCase);
    static Format? Find(string path) => Formats.FirstOrDefault(f => f.Extensions.Any(e => HasExt(path, e)));
    static string? ConverterOf(string path) => Converters.FirstOrDefault(c => HasExt(path, c.Key) && !string.IsNullOrWhiteSpace(c.Value)).Value;

    public static string SupportedList =>
        string.Join(", ", Formats.SelectMany(f => f.Extensions).Concat(Converters.Keys).Select(e => e.TrimStart('.')).Distinct());

    public static bool IsUrl(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    public static bool IsSupported(string path) => Find(path) != null || ConverterOf(path) != null;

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
            if (IsUrl(path)) return Libraries.AddOn("web").Open(path);
            if (ConverterOf(path) is { } command)
            {
                var converted = Convert(path, command);
                bool markup = MarkupStart.IsMatch(Encoding.Latin1.GetString(converted, 0, Math.Min(converted.Length, 200)));
                return Libraries.AddOn(markup ? "web" : "docs").Open(path, converted);
            }
            if (Find(path) is { } format) return format.Open(path);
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

    /// <summary>What the user's converter prints for a file.</summary>
    static byte[] Convert(string path, string command)
    {
        var full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full)) throw new BookException("File not found: " + full);
        if (!command.Contains("{file}")) command += " {file}";
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5)); // a program that hangs must not block folio
        string error;
        try
        {
            var run = External.Run(External.Command(command, name => name == "file" ? full : null), limit.Token);
            if (run.Ok && run.Output.Length > 0) return run.Output;
            error = run.Ok ? "it printed nothing" : run.Error;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { error = e.Message; }
        throw new BookException($"The converter for this file failed: {error}");
    }

    /// <summary>(title, author, tags) without parsing the whole book; (null, null, "") when unreadable.</summary>
    public static (string? Title, string? Author, string Tags) ReadMetadata(string path)
    {
        try
        {
            if (Find(path)?.Meta?.Invoke(path) is not { } meta) return (null, null, "");
            return (Clean(meta.Title), Clean(meta.Creator), Data.Tags.FromFile(meta.Tags));
        }
        catch (Exception)
        {
            return (null, null, "");
        }
    }

    /// <summary>Cover image bytes, or null.</summary>
    public static byte[]? ExtractCover(string path)
    {
        try
        {
            return Find(path)?.Cover?.Invoke(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    static string? Clean(string? s)
    {
        if (s == null) return null;
        s = WhitespaceRx.Replace(s, " ").Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>The first characters of a page, after a byte order mark (UTF-8, read as Latin-1).</summary>
    static readonly Regex MarkupStart = new(@"^(\u00EF\u00BB\u00BF)?\s*<[!?a-zA-Z]");
    static readonly Regex WhitespaceRx = new(@"\s+");

    // ------------------------------------------------------------- XML helpers
    static Ebooks() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static readonly XmlReaderSettings XmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        CheckCharacters = false,
    };

    public static XDocument LoadXml(byte[] data)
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
    public static string DecodeMarkup(byte[] data, string? httpCharset = null)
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
        var m = CharsetRx.Match(head);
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

    static readonly Regex CharsetRx = new(@"(?:encoding|charset)\s*=\s*[""']?([A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string ImageName(string src, byte[] data)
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
    /// <summary>The add-on that would open the book.</summary>
    public string? AddOn { get; init; }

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
