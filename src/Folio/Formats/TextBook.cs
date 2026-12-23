using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;

namespace Folio.Formats;

/// <summary>Documents without chapters of their own: TXT, Markdown, DOCX and DOC. They become HTML, cut at the headings.</summary>
public sealed partial class TextBook : HtmlEbook
{
    /// <summary>A chapter gets at least this much HTML, so that a short section does not start a new page.</summary>
    const int ChapterSize = 30_000;

    static readonly MarkdownPipeline Markdown = new MarkdownPipelineBuilder().UseAdvancedExtensions().UseYamlFrontMatter().Build();

    readonly List<string> _chapters = new();
    readonly Func<string, byte[]?> _image;

    public TextBook(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        var data = File.ReadAllBytes(Path);
        _image = LocalImage;
        string html;
        // Word opens files whatever their extension says, so there are .doc files with something else inside
        bool word = HasExt(path, ".doc", ".docx");
        if (word && data.AsSpan().StartsWith("PK"u8))
        {
            var docx = new DocxReader(data);
            html = docx.Html;
            Meta = docx.Meta;
            _image = docx.Image;
        }
        else if (word && data.AsSpan().StartsWith(DocReader.Signature)) html = DocReader.ToHtml(data);
        else if (word && data.AsSpan().StartsWith("{\\rtf"u8)) throw new BookException("This is an RTF file. Save it as DOCX to read it.");
        else if (word) html = Ebooks.DecodeMarkup(data); // a web page saved as .doc
        else if (HasExt(path, ".txt")) html = TextToHtml(DecodeText(data));
        else html = Checkbox().Replace(CellEnd().Replace(Markdig.Markdown.ToHtml(DecodeText(data), Markdown), "$0 | "), m => m.Value.Contains("checked") ? "☑" : "☐");

        Split(html);
        if (HasExt(path, ".md", ".markdown") && Heading().Match(html) is { Success: true } h && h.Groups[1].Value == "1")
            Meta = new BookMeta(Title: Label(h));
    }

    static bool HasExt(string path, params string[] exts) => exts.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public override int ChapterCount => _chapters.Count;
    protected override string ChapterHtml(int index) => _chapters[index];
    public override byte[]? GetCover() => null;

    public override (string Name, byte[] Data)? GetImage(int chapter, string src) =>
        _image(src) is { } data ? (Ebooks.ImageName(src, data), data) : null;

    /// <summary>Only files next to the document: a web or network address would tell others that it was opened.</summary>
    byte[]? LocalImage(string src)
    {
        if (System.IO.Path.IsPathRooted(src) || src.Contains(':')) return null;
        var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, src.Split('?', '#')[0]);
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }

    // ------------------------------------------------------------- chapters
    void Split(string html)
    {
        var toc = new List<TocEntry>();
        var heads = Heading().Matches(html);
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
        Spaces().Replace(WebUtility.HtmlDecode(Tag().Replace(heading.Groups[2].Value, "")), " ").Trim();

    [GeneratedRegex(@"<h([1-6])\b[^>]*>(.*?)</h\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Heading();
    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"</t[dh]>(?=\s*<t[dh])")]
    private static partial Regex CellEnd();
    [GeneratedRegex(@"<input\b[^>]*type=""checkbox""[^>]*>")]
    private static partial Regex Checkbox();

    // ----------------------------------------------------------------- text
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

    internal static string TextToHtml(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Replace('\f', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++) lines[i] = lines[i].TrimEnd();
        var full = lines.Where(l => l.Length > 0).Select(l => l.Length).Order().ToList();
        if (full.Count == 0) return "";
        // three kinds of files: each line is a paragraph, lines cut at a fixed width, or short lines (notes, verse)
        bool lineIsParagraph = full.Where(n => n > 100).Sum() > full.Sum() / 2;
        bool wrapped = !lineIsParagraph && full[full.Count / 2] > 50;

        var sb = new StringBuilder();
        bool open = false;
        void Close()
        {
            if (open) sb.Append("</p>\n");
            open = false;
        }
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) { Close(); continue; }
            var trimmed = line.TrimStart();
            bool alone = (i == 0 || lines[i - 1].Length == 0) && (i == lines.Length - 1 || lines[i + 1].Length == 0);
            if (trimmed.Length < 80 && (alone || lineIsParagraph) && ChapterLine().IsMatch(trimmed))
            {
                Close();
                sb.Append("<h2>").Append(WebUtility.HtmlEncode(trimmed)).Append("</h2>\n");
                continue;
            }
            // in cut text only the first line of a paragraph may be indented
            bool indented = trimmed.Length < line.Length && i > 0 && lines[i - 1].Length > 0 && !char.IsWhiteSpace(lines[i - 1][0]);
            if (lineIsParagraph || (wrapped && indented)) Close();
            if (!open) sb.Append("<p>");
            else sb.Append(wrapped ? "\n" : "<br/>\n");
            open = true;
            // short lines keep their columns
            if (!lineIsParagraph && !wrapped) trimmed = trimmed.Replace("\t", "    ").Replace("  ", "\u00A0\u00A0");
            sb.Append(WebUtility.HtmlEncode(trimmed));
        }
        Close();
        return sb.ToString();
    }

    [GeneratedRegex(@"^(((chapter|part|book|kapitel|teil|глава|часть|книга|раздзел|частка|кніга)\s+([\dIVXLC]+|\p{L}+)\b)|(prologue|epilogue|prolog|epilog|vorwort|nachwort|пролог|эпилог|предисловие|послесловие|пралог|эпілог|прадмова)\.?$)", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterLine();
}
