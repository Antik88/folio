using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Folio;

/// <summary>A file of a book. Length is 0 if the catalog does not say it.</summary>
sealed record BookFile(string Url, string Extension, long Length);

/// <summary>A line of the list: a book if it has files, otherwise a link to another page.</summary>
sealed record Entry(string Title, string? Author, string? Page, List<BookFile> Files);

/// <summary>A page of an OPDS 1 catalog, which is an Atom feed.</summary>
sealed record Feed(string Title, List<Entry> Entries, string? Next, string? Search, string? SearchDescription)
{
    /// <summary>The files that folio reads, the best first. Other files, such as audio, are not in the list.</summary>
    static readonly (string Type, string Extension)[] Types =
    [
        ("application/epub+zip", ".epub"), ("application/x-mobi8-ebook", ".azw3"), ("application/x-mobipocket-ebook", ".mobi"),
        ("application/fb2+zip", ".fb2.zip"), ("application/fb2+xml", ".fb2"), ("application/fb2", ".fb2"), ("text/fb2+xml", ".fb2"),
        ("application/pdf", ".pdf"),
    ];

    /// <summary>The best format. The largest file of a format has the pictures of the book.</summary>
    public static BookFile Best(IEnumerable<BookFile> files) =>
        files.OrderBy(f => Array.FindIndex(Types, t => t.Extension == f.Extension)).ThenByDescending(f => f.Length).First();

    /// <exception cref="XmlException">The page is not a catalog.</exception>
    public static Feed Parse(Stream xml, Uri address)
    {
        var root = Load(xml);
        if (root.Name.LocalName != "feed") throw new XmlException("this page is not an OPDS catalog");
        var links = Links(root, address).ToList();
        var search = links.Where(l => l.Rel == "search").ToList();
        return new(Text(root, "title") ?? address.Host, [.. All(root, "entry").Select(e => ReadEntry(e, address)).OfType<Entry>()],
            links.FirstOrDefault(l => l.Rel == "next").Url,
            search.FirstOrDefault(l => l.Url.Contains("{searchTerms}")).Url,
            search.FirstOrDefault(l => l.Type.Contains("opensearchdescription")).Url);
    }

    /// <summary>The search address in an OpenSearch description, or null.</summary>
    public static string? ReadSearch(Stream xml, Uri address) => Load(xml).Elements().Where(e => e.Name.LocalName == "Url")
        .Where(e => ((string?)e.Attribute("type"))?.Contains("atom+xml") == true)
        .Select(e => Absolute(address, (string?)e.Attribute("template"))).FirstOrDefault(u => u?.Contains("{searchTerms}") == true);

    static Entry? ReadEntry(XElement entry, Uri address)
    {
        var links = Links(entry, address).ToList();
        // the other kinds of acquisition cost money or need a library card
        var files = links.Where(l => l.Rel is "http://opds-spec.org/acquisition" or "http://opds-spec.org/acquisition/open-access")
            .Select(l => new BookFile(l.Url, Types.FirstOrDefault(t => t.Type == l.Type).Extension, l.Length)).Where(f => f.Extension != null).ToList();
        var pages = links.Where(l => l.Type.StartsWith("application/atom+xml") && l.Rel is not ("self" or "related" or "search" or "start" or "up")).ToList();
        var page = files.Count > 0 ? null : pages.OrderBy(l => l.Rel == "subsection" ? 0 : 1).FirstOrDefault().Url;
        if (files.Count == 0 && page == null) return null;
        var author = string.Join(", ", All(entry, "author").Select(a => Text(a, "name")).OfType<string>());
        // Gutenberg has the author of a book there, and other catalogs the number of books in a category
        if (author.Length == 0) author = page == null ? "" : Text(entry, "content") ?? "";
        return new(Text(entry, "title") ?? "?", author.Length > 0 ? author : null, page, files);
    }

    static XElement Load(Stream xml)
    {
        using var reader = XmlReader.Create(xml, new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return XElement.Load(reader);
    }

    static IEnumerable<XElement> All(XElement parent, string name) => parent.Elements().Where(e => e.Name.LocalName == name);

    /// <summary>The text on one line, without the codes that control a terminal.</summary>
    static string? Text(XElement parent, string name)
    {
        var text = All(parent, name).FirstOrDefault()?.Value;
        text = text == null ? "" : Regex.Replace(Regex.Replace(text, @"\s+", " "), @"\p{C}+", "").Trim();
        return text.Length > 0 ? text : null;
    }

    static IEnumerable<(string Rel, string Type, string Url, long Length)> Links(XElement parent, Uri address)
    {
        foreach (var link in All(parent, "link"))
            if (Absolute(address, (string?)link.Attribute("href")) is { } url)
                yield return ((string?)link.Attribute("rel") ?? "", ((string?)link.Attribute("type") ?? "").Replace(" ", "").ToLowerInvariant(), url,
                    long.TryParse((string?)link.Attribute("length"), out var length) ? length : 0);
    }

    static string? Absolute(Uri address, string? link) =>
        link != null && Uri.TryCreate(address, link, out var url) && url.Scheme is "http" or "https" ? url.AbsoluteUri.Replace("%7BsearchTerms%7D", "{searchTerms}") : null;
}
