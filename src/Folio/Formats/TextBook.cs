using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Folio.Formats;

/// <summary>A document without chapters of its own. An add-on makes it HTML, and this class cuts it at the headings.</summary>
public sealed class TextBook : HtmlEbook
{
    /// <summary>A chapter gets at least this much HTML, so that a short section does not start a new page.</summary>
    const int ChapterSize = 30_000;

    readonly List<string> _chapters = new();
    readonly Func<string, byte[]?> _image;

    /// <param name="image">Finds an image of the document. Without it, folio looks for a file next to the document.</param>
    public TextBook(string path, string html, BookMeta? meta = null, Func<string, byte[]?>? image = null)
    {
        Path = System.IO.Path.GetFullPath(path);
        Meta = meta ?? Meta;
        _image = image ?? (src => LocalImage(Path, src));
        Split(html);
    }

    public override int ChapterCount => _chapters.Count;
    protected override string ChapterHtml(int index) => _chapters[index];
    public override byte[]? GetCover() => null;

    public override (string Name, byte[] Data)? GetImage(int chapter, string src) =>
        _image(src) is { } data ? (Ebooks.ImageName(src, data), data) : null;

    /// <summary>Only files next to the document: a web or network address would tell others that it was opened.</summary>
    public static byte[]? LocalImage(string document, string src)
    {
        if (System.IO.Path.IsPathRooted(src) || src.Contains(':')) return null;
        var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(document)!, src.Split('?', '#')[0]);
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }

    /// <summary>The first heading, if it is one of the highest level.</summary>
    public static string? Title(string html) => Heading.Match(html) is { Success: true } h && h.Groups[1].Value == "1" ? Label(h) : null;

    void Split(string html)
    {
        var toc = new List<TocEntry>();
        var heads = Heading.Matches(html);
        int top = heads.Select(h => h.Groups[1].Value[0] - '0').DefaultIfEmpty(1).Min();
        var chapter = new StringBuilder();
        int at = 0;
        foreach (Match h in heads)
        {
            chapter.Append(html, at, h.Index - at);
            at = h.Index;
            if (chapter.Length >= ChapterSize)
            {
                _chapters.Add(chapter.ToString());
                chapter.Clear();
            }
            var label = Label(h);
            if (label.Length == 0) continue;
            string id = $"folio-{toc.Count}";
            chapter.Append($"<a id=\"{id}\"></a>");
            toc.Add(new TocEntry(new string(' ', 2 * (h.Groups[1].Value[0] - '0' - top)) + label, _chapters.Count, id));
        }
        chapter.Append(html, at, html.Length - at);
        _chapters.Add(chapter.ToString());
        Toc = toc;
    }

    static string Label(Match heading) =>
        Spaces.Replace(WebUtility.HtmlDecode(Tag.Replace(heading.Groups[2].Value, "")), " ").Trim();

    static readonly Regex Heading = new(@"<h([1-6])\b[^>]*>(.*?)</h\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Tag = new("<[^>]+>");
    static readonly Regex Spaces = new(@"\s+");

    /// <summary>UTF-8 or UTF-16 text; else the Cyrillic code page that gives the most usual letters, or Western European.</summary>
    public static string DecodeText(byte[] data)
    {
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { }

        // in Cyrillic text most letters are above 127, in German or French text only a few are
        int high = data.Count(b => b >= 0x80), ascii = data.Count(b => char.IsAsciiLetter((char)b));
        if (high < ascii / 2) return Encoding.GetEncoding(1252).GetString(data);
        return new[] { 1251, 20866, 866 }.Select(cp => Encoding.GetEncoding(cp).GetString(data))
            .MaxBy(s => s.Count(c => "оеаинтсрвл".Contains(c)))!;
    }
}
