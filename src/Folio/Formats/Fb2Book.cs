using System.IO.Compression;
using System.Xml.Linq;
using Folio.Text;

namespace Folio.Formats;

/// <summary>FictionBook 2 (.fb2 and .fb2.zip).</summary>
public sealed class Fb2Book : IEbook
{
    readonly XDocument _xml;
    readonly List<XElement> _chapters = new();
    readonly Dictionary<XElement, string> _sectionIds = new();
    readonly Dictionary<string, XElement> _binaries = new(StringComparer.Ordinal);

    public string Path { get; }
    public BookMeta Meta { get; }
    public int ChapterCount => _chapters.Count;
    public IReadOnlyList<TocEntry> Toc { get; }

    public Fb2Book(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        _xml = Load(Path);
        var root = _xml.Root ?? throw new InvalidDataException("empty FB2 document");
        Meta = ReadMeta(root);

        foreach (var bin in root.Elements().Where(e => e.Name.LocalName == "binary"))
            if ((string?)bin.Attribute("id") is { } id) _binaries.TryAdd(id, bin);

        var toc = new List<TocEntry>();
        int n = 0;
        foreach (var body in root.Elements().Where(e => e.Name.LocalName == "body"))
        {
            // leading title/epigraph/image of a body form one chapter, then one chapter per section
            XElement? pendingIntro = null;
            foreach (var child in body.Elements())
            {
                if (child.Name.LocalName != "section")
                {
                    if (pendingIntro == null)
                    {
                        pendingIntro = new XElement(child.Name.Namespace + "section");
                        _chapters.Add(pendingIntro);
                        var bodyName = (string?)body.Attribute("name");
                        var t = TitleOf(child) ?? (bodyName is "notes" or "comments" ? (bodyName == "notes" ? "Notes" : "Comments") : null);
                        if (t != null && child.Name.LocalName == "title") toc.Add(new TocEntry(t, _chapters.Count - 1, null));
                    }
                    pendingIntro.Add(new XElement(child));
                    continue;
                }
                pendingIntro = null;
                _chapters.Add(child);
                int chapter = _chapters.Count - 1;
                Walk(child, 0, chapter, top: true);
            }
        }

        void Walk(XElement section, int depth, int chapter, bool top)
        {
            var title = TitleOf(section);
            if (title != null)
            {
                string? anchor = null;
                if (!top)
                {
                    anchor = (string?)section.Attribute("id") ?? $"folio-section-{++n}";
                    _sectionIds[section] = anchor;
                }
                toc.Add(new TocEntry(new string(' ', 2 * depth) + title, chapter, anchor));
            }
            foreach (var sub in section.Elements().Where(e => e.Name.LocalName == "section"))
                Walk(sub, title != null ? depth + 1 : depth, chapter, top: false);
        }

        if (_chapters.Count == 0) throw new InvalidDataException("the book has no body");
        Toc = toc;
    }

    static string? TitleOf(XElement e)
    {
        var title = e.Name.LocalName == "title" ? e : e.Elements().FirstOrDefault(x => x.Name.LocalName == "title");
        if (title == null) return null;
        var parts = title.Elements().Where(x => x.Name.LocalName == "p").Select(p => p.Value.Trim()).Where(s => s.Length > 0).ToList();
        var label = parts.Count > 0 ? string.Join(". ", parts) : title.Value;
        label = string.Join(' ', label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return label.Length == 0 ? null : label;
    }

    static XDocument Load(string path)
    {
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".fb2", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("no .fb2 file inside the zip");
            using var s = entry.Open();
            return Ebooks.LoadXml(s);
        }
        using var fs = File.OpenRead(path);
        return Ebooks.LoadXml(fs);
    }

    public Document LoadChapter(int index)
    {
        var b = new DocumentBuilder();
        int heading = 0, indent = 0, bold = 0, italic = 0, code = 0;
        b.KindProvider = () =>
            heading > 0 ? (BlockKind.Heading, 0)
            : indent > 0 ? (BlockKind.Indent, indent - 1)
            : (BlockKind.Para, 0);

        void Style()
        {
            var s = TextStyle.None;
            if (bold > 0 || heading > 0) s |= TextStyle.Bold;
            if (italic > 0) s |= TextStyle.Italic;
            if (code > 0) s |= TextStyle.Code;
            b.Style = s;
        }

        void Inline(XElement e)
        {
            foreach (var node in e.Nodes())
            {
                if (node is XText t) { b.Text(t.Value); continue; }
                if (node is not XElement c) continue;
                Element(c);
            }
        }

        void Element(XElement e)
        {
            if ((string?)e.Attribute("id") is { } id) b.Anchor(id);
            if (_sectionIds.TryGetValue(e, out var sid)) b.Anchor(sid);
            switch (e.Name.LocalName)
            {
                case "section":
                    b.Break();
                    Inline(e);
                    b.Break();
                    break;
                case "title":
                case "subtitle":
                    b.Break();
                    heading++; Style();
                    Inline(e);
                    b.Break();
                    heading--; Style();
                    break;
                case "p":
                    b.Break();
                    Inline(e);
                    b.Break();
                    break;
                case "v":
                    b.Flush();
                    Inline(e);
                    b.Break(gapAfter: false);
                    break;
                case "stanza":
                    b.Flush();
                    Inline(e);
                    b.Break();
                    break;
                case "poem":
                case "epigraph":
                case "cite":
                case "annotation":
                    b.Break();
                    indent++;
                    Inline(e);
                    b.Break();
                    indent--;
                    break;
                case "text-author":
                    b.Break();
                    italic++; Style();
                    Inline(e);
                    b.Break();
                    italic--; Style();
                    break;
                case "empty-line":
                    b.BlankLine();
                    break;
                case "emphasis":
                    italic++; Style();
                    Inline(e);
                    italic--; Style();
                    break;
                case "strong":
                    bold++; Style();
                    Inline(e);
                    bold--; Style();
                    break;
                case "code":
                    code++; Style();
                    Inline(e);
                    code--; Style();
                    break;
                case "sup":
                case "sub":
                {
                    int start = b.Length;
                    Inline(e);
                    HtmlToDocument.Script(b, start, e.Name.LocalName == "sup");
                    break;
                }
                case "image":
                {
                    var href = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
                    if (!string.IsNullOrEmpty(href)) b.Image(href);
                    break;
                }
                case "table":
                    b.Break();
                    Inline(e);
                    b.Break();
                    break;
                case "tr":
                    b.Break(gapAfter: false);
                    Inline(e);
                    b.Break(gapAfter: false);
                    break;
                case "td":
                case "th":
                    if (b.HasText) b.Text(" ");
                    Inline(e);
                    break;
                case "binary":
                case "description":
                    break;
                default:
                    Inline(e);
                    break;
            }
        }

        Element(_chapters[index]);
        return b.Finish();
    }

    public (string Name, byte[] Data)? GetImage(int chapter, string src)
    {
        var id = src.TrimStart('#');
        if (!_binaries.TryGetValue(id, out var bin)) return null;
        try
        {
            var data = Convert.FromBase64String(bin.Value.Trim());
            var type = (string?)bin.Attribute("content-type") ?? "";
            var ext = type.Contains('/') ? "." + type.Split('/')[1].Replace("jpeg", "jpg") : "";
            return (System.IO.Path.HasExtension(id) ? id : id + ext, data);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public byte[]? GetCover() => CoverOf(_xml);

    public void Dispose() { }

    // ------------------------------------------------------------- static
    public static BookMeta ReadMeta(string path)
    {
        // a full parse is fine: FB2 files are a few MB at most
        var xml = Load(path);
        return ReadMeta(xml.Root ?? throw new InvalidDataException("empty FB2 document"));
    }

    public static byte[]? ReadCover(string path) => CoverOf(Load(path));

    static byte[]? CoverOf(XDocument xml)
    {
        var root = xml.Root;
        if (root == null) return null;
        var cover = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "coverpage");
        var href = cover?.Descendants().Where(e => e.Name.LocalName == "image")
            .Select(i => i.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value)
            .FirstOrDefault(h => !string.IsNullOrEmpty(h));
        if (href == null) return null;
        var id = href.TrimStart('#');
        var bin = root.Elements().FirstOrDefault(e => e.Name.LocalName == "binary" && (string?)e.Attribute("id") == id);
        if (bin == null) return null;
        try { return Convert.FromBase64String(bin.Value.Trim()); }
        catch (FormatException) { return null; }
    }

    static BookMeta ReadMeta(XElement root)
    {
        var desc = root.Elements().FirstOrDefault(e => e.Name.LocalName == "description");
        var ti = desc?.Elements().FirstOrDefault(e => e.Name.LocalName == "title-info");
        XElement? Child(XElement? p, string name) => p?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        string? Val(XElement? e) => e == null ? null : (e.Value.Trim() is { Length: > 0 } v ? v : null);

        var authors = new List<string>();
        foreach (var a in ti?.Elements().Where(e => e.Name.LocalName == "author") ?? [])
        {
            var parts = new[] { "first-name", "middle-name", "last-name" }.Select(n => Val(Child(a, n))).Where(s => s != null).ToList();
            var name = parts.Count > 0 ? string.Join(' ', parts) : Val(Child(a, "nickname"));
            if (name != null) authors.Add(name);
        }
        var pub = Child(desc, "publish-info");
        return new BookMeta(
            Title: Val(Child(ti, "book-title")),
            Creator: authors.Count > 0 ? string.Join(", ", authors) : null,
            Description: Val(Child(ti, "annotation")),
            Publisher: Val(Child(pub, "publisher")),
            Date: Val(Child(ti, "date")) ?? Val(Child(pub, "year")),
            Language: Val(Child(ti, "lang")),
            Format: "FB2",
            Identifier: Val(Child(Child(desc, "document-info"), "id")) ?? Val(Child(pub, "isbn")),
            // the genres are codes, for example sf_fantasy
            Tags: ti?.Elements().Where(e => e.Name.LocalName == "genre").Select(e => e.Value.Replace('_', ' '))
                .Append(Val(Child(ti, "keywords")) ?? "").ToList());
    }
}
