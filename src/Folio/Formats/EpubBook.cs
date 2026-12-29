using System.IO.Compression;
using System.Xml.Linq;

namespace Folio.Formats;

public sealed class EpubBook : HtmlEbook
{
    readonly ZipArchive _zip;
    readonly Dictionary<string, ZipArchiveEntry> _entries;
    readonly object _lock = new();
    readonly List<string> _chapters = new(); // zip paths, reading order
    string _opfPath = "";
    XDocument? _opf;

    public EpubBook(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        _zip = ZipFile.OpenRead(Path);
        try
        {
            _entries = Index(_zip);
            Initialize();
        }
        catch
        {
            _zip.Dispose();
            throw;
        }
    }

    public override int ChapterCount => _chapters.Count;

    static Dictionary<string, ZipArchiveEntry> Index(ZipArchive zip)
    {
        var d = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var e in zip.Entries) d.TryAdd(e.FullName.Replace('\\', '/'), e);
        return d;
    }

    // -------------------------------------------------------------- package
    record Item(string Id, string Href, string MediaType, string Properties);

    sealed class Package
    {
        public string OpfPath = "";
        public string OpfDir = "";
        public XDocument Opf = null!;
        public readonly Dictionary<string, Item> Items = new(StringComparer.Ordinal);
        public readonly List<string> Order = new();
        public readonly List<string> Spine = new();
        public string? SpineToc;
        public string Version = "2.0";
    }

    static Package ReadPackage(Func<string, byte[]?> read)
    {
        var containerBytes = read("META-INF/container.xml") ?? throw new InvalidDataException("META-INF/container.xml is missing");
        var container = Ebooks.LoadXml(containerBytes);
        var rootfile = container.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")
                       ?? throw new InvalidDataException("no rootfile in container.xml");
        var pkg = new Package { OpfPath = (string?)rootfile.Attribute("full-path") ?? throw new InvalidDataException("rootfile without full-path") };
        pkg.OpfDir = PathDir(pkg.OpfPath);
        pkg.Opf = Ebooks.LoadXml(read(pkg.OpfPath) ?? throw new InvalidDataException($"{pkg.OpfPath} is missing"));
        pkg.Version = (string?)pkg.Opf.Root?.Attribute("version") ?? "2.0";
        foreach (var el in pkg.Opf.Descendants())
        {
            switch (el.Name.LocalName)
            {
                case "item":
                {
                    var id = (string?)el.Attribute("id") ?? "";
                    var item = new Item(id, (string?)el.Attribute("href") ?? "", (string?)el.Attribute("media-type") ?? "", (string?)el.Attribute("properties") ?? "");
                    if (pkg.Items.TryAdd(id, item)) pkg.Order.Add(id);
                    break;
                }
                case "spine":
                    pkg.SpineToc = (string?)el.Attribute("toc");
                    break;
                case "itemref":
                    if ((string?)el.Attribute("idref") is { } idref) pkg.Spine.Add(idref);
                    break;
            }
        }
        return pkg;
    }

    byte[]? Read(string zipPath)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(zipPath, out var e))
            {
                e = _entries.FirstOrDefault(kv => string.Equals(kv.Key, zipPath, StringComparison.OrdinalIgnoreCase)).Value;
                if (e == null) return null;
            }
            using var s = e.Open();
            using var ms = new MemoryStream((int)Math.Max(0, Math.Min(e.Length, int.MaxValue)));
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    void Initialize()
    {
        var pkg = ReadPackage(Read);
        _opf = pkg.Opf;
        _opfPath = pkg.OpfPath;
        Meta = ReadMeta(pkg.Opf);

        foreach (var idref in pkg.Spine)
        {
            if (!pkg.Items.TryGetValue(idref, out var item)) continue;
            if (item.MediaType == "application/x-dtbncx+xml") continue;
            _chapters.Add(Resolve(pkg.OpfDir, item.Href));
        }
        if (_chapters.Count == 0)
            throw new InvalidDataException("the book has no readable contents");
        if (HasEncryptedChapters()) throw new BookException("DRM-protected book");

        Toc = ReadToc(pkg);
    }

    /// <summary>Only chapters matter: many readable books list obfuscated fonts in encryption.xml.</summary>
    bool HasEncryptedChapters()
    {
        if (Read("META-INF/encryption.xml") is not { } bytes) return false;
        XDocument xml;
        try { xml = Ebooks.LoadXml(bytes); }
        catch (System.Xml.XmlException) { return false; }
        var chapters = _chapters.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return xml.Descendants().Where(e => e.Name.LocalName == "CipherReference")
            .Any(e => (string?)e.Attribute("URI") is { } uri && chapters.Contains(Resolve("", uri)));
    }

    List<TocEntry> ReadToc(Package pkg)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < _chapters.Count; i++) index.TryAdd(_chapters[i], i);

        var result = new List<TocEntry>();
        void Add(string label, string href, string baseDir, int depth)
        {
            label = string.Join(' ', label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (label.Length == 0) return;
            var parts = href.Split('#', 2);
            var target = parts[0].Length == 0 ? null : Resolve(baseDir, parts[0]);
            if (target == null || !index.TryGetValue(target, out int ci)) return;
            result.Add(new TocEntry(new string(' ', 2 * depth) + label, ci, parts.Length == 2 && parts[1].Length > 0 ? Uri.UnescapeDataString(parts[1]) : null));
        }

        // EPUB 3 navigation document
        var nav = pkg.Order.Select(id => pkg.Items[id]).FirstOrDefault(i => i.Properties.Split(' ').Contains("nav"));
        if (nav != null)
        {
            try
            {
                var navPath = Resolve(pkg.OpfDir, nav.Href);
                var bytes = Read(navPath);
                if (bytes != null)
                {
                    var doc = Ebooks.LoadXml(bytes);
                    var tocNav = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "nav" &&
                                     e.Attributes().Any(a => a.Name.LocalName == "type" && a.Value.Split(' ').Contains("toc")))
                                 ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "nav");
                    if (tocNav != null)
                    {
                        foreach (var a in tocNav.Descendants().Where(e => e.Name.LocalName == "a"))
                        {
                            int depth = a.Ancestors().TakeWhile(x => x != tocNav).Count(x => x.Name.LocalName is "ol" or "ul") - 1;
                            Add(a.Value, (string?)a.Attribute("href") ?? "", PathDir(navPath), Math.Max(0, depth));
                        }
                    }
                }
            }
            catch (System.Xml.XmlException) { }
            if (result.Count > 0) return result;
        }

        // EPUB 2 NCX
        var ncx = (pkg.SpineToc != null && pkg.Items.TryGetValue(pkg.SpineToc, out var t) ? t : null)
                  ?? pkg.Order.Select(id => pkg.Items[id]).FirstOrDefault(i => i.MediaType == "application/x-dtbncx+xml");
        if (ncx != null)
        {
            try
            {
                var ncxPath = Resolve(pkg.OpfDir, ncx.Href);
                var bytes = Read(ncxPath);
                if (bytes != null)
                {
                    var doc = Ebooks.LoadXml(bytes);
                    foreach (var np in doc.Descendants().Where(e => e.Name.LocalName == "navPoint"))
                    {
                        var label = np.Elements().FirstOrDefault(e => e.Name.LocalName == "navLabel")?.Value ?? "";
                        var src = (string?)np.Elements().FirstOrDefault(e => e.Name.LocalName == "content")?.Attribute("src") ?? "";
                        int depth = np.Ancestors().Count(x => x.Name.LocalName == "navPoint");
                        Add(label, src, PathDir(ncxPath), depth);
                    }
                }
            }
            catch (System.Xml.XmlException) { }
        }
        return result;
    }

    protected override string ChapterHtml(int index)
    {
        var bytes = Read(_chapters[index]) ?? throw new InvalidDataException($"{_chapters[index]} is missing from the book");
        return Ebooks.DecodeMarkup(bytes);
    }

    public override (string Name, byte[] Data)? GetImage(int chapter, string src)
    {
        if (chapter < 0 || chapter >= _chapters.Count) chapter = 0;
        var p = Resolve(PathDir(_chapters[chapter]), src.Split('#')[0]);
        var data = Read(p);
        return data == null ? null : (Ebooks.ImageName(p, data), data);
    }

    public override byte[]? GetCover() => _opf == null ? null : CoverFromOpf(_opf, PathDir(_opfPath), Read);

    public override void Dispose() => _zip.Dispose();

    // ------------------------------------------------------- static helpers
    public static BookMeta ReadMeta(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entries = Index(zip);
        return ReadMeta(ReadPackage(p => ReadEntry(entries, p)).Opf);
    }

    public static byte[]? ReadCover(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entries = Index(zip);
        var pkg = ReadPackage(p => ReadEntry(entries, p));
        return CoverFromOpf(pkg.Opf, pkg.OpfDir, p => ReadEntry(entries, p));
    }

    static byte[]? ReadEntry(Dictionary<string, ZipArchiveEntry> entries, string p)
    {
        if (!entries.TryGetValue(p, out var e))
        {
            e = entries.FirstOrDefault(kv => string.Equals(kv.Key, p, StringComparison.OrdinalIgnoreCase)).Value;
            if (e == null) return null;
        }
        using var s = e.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    static BookMeta ReadMeta(XDocument opf)
    {
        List<string> All(string name) =>
            opf.Descendants().Where(e => e.Name.LocalName == name && e.Name.NamespaceName.Contains("purl.org/dc")).Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList();
        string? Dc(string name)
        {
            var els = All(name);
            if (els.Count == 0) return null;
            return name == "creator" ? string.Join(", ", els.Distinct()) : els[0];
        }
        return new BookMeta(
            Title: Dc("title"),
            Creator: Dc("creator"),
            Description: Dc("description"),
            Publisher: Dc("publisher"),
            Date: Dc("date"),
            Language: Dc("language"),
            Format: Dc("format"),
            Identifier: Dc("identifier"),
            Source: Dc("source"),
            Tags: All("subject"));
    }

    static readonly string[] ImageExts = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp"];

    /// <summary>Cover bytes from an OPF package document (same search order as epyl).</summary>
    internal static byte[]? CoverFromOpf(XDocument opf, string opfDir, Func<string, byte[]?> read)
    {
        var items = new Dictionary<string, (string href, string mt, string props)>(StringComparer.Ordinal);
        var order = new List<string>();
        var metas = new List<XElement>();
        var refs = new List<XElement>();
        foreach (var el in opf.Descendants())
        {
            switch (el.Name.LocalName)
            {
                case "item":
                    var id = (string?)el.Attribute("id") ?? "";
                    if (items.TryAdd(id, ((string?)el.Attribute("href") ?? "", (string?)el.Attribute("media-type") ?? "", (string?)el.Attribute("properties") ?? "")))
                        order.Add(id);
                    break;
                case "meta": metas.Add(el); break;
                case "reference": refs.Add(el); break;
            }
        }

        bool IsImage(string id) => items[id].mt.StartsWith("image/") || ImageExts.Any(x => items[id].href.EndsWith(x, StringComparison.OrdinalIgnoreCase));

        var candidates = new List<string>();
        candidates.AddRange(order.Where(i => items[i].props.Split(' ').Contains("cover-image")));
        foreach (var m in metas)
        {
            if (!string.Equals((string?)m.Attribute("name"), "cover", StringComparison.OrdinalIgnoreCase)) continue;
            var c = (string?)m.Attribute("content") ?? "";
            if (items.ContainsKey(c)) candidates.Add(c);
            else candidates.AddRange(order.Where(i => items[i].href == c));
        }
        candidates.AddRange(order.Where(i => IsImage(i) && (i + items[i].href).Contains("cover", StringComparison.OrdinalIgnoreCase)));

        foreach (var id in candidates)
        {
            if (!items.ContainsKey(id) || !IsImage(id)) continue;
            var data = read(Resolve(opfDir, items[id].href));
            if (data is { Length: > 0 }) return data;
        }

        // <guide><reference type="cover" href="cover.xhtml"/>: the first picture on that page
        var pages = refs.Where(r => ((string?)r.Attribute("type"))?.ToLowerInvariant() is "cover" or "title-page")
                        .Select(r => (string?)r.Attribute("href") ?? "").ToList();
        pages.AddRange(order.Take(3).Where(i => (i + items[i].href).Contains("cover", StringComparison.OrdinalIgnoreCase) && !IsImage(i)).Select(i => items[i].href));
        foreach (var href in pages)
        {
            try
            {
                var pagePath = Resolve(opfDir, href.Split('#')[0]);
                var bytes = read(pagePath);
                if (bytes == null) continue;
                foreach (var t in Text.HtmlTokenizer.Tokenize(Ebooks.DecodeMarkup(bytes)))
                {
                    if (t.Kind != Text.HtmlTokenizer.Kind.Start || t.Name is not ("img" or "image")) continue;
                    var src = t.Name == "img" ? t.Attr("src") : t.Attr("href");
                    if (string.IsNullOrEmpty(src)) continue;
                    var data = read(Resolve(PathDir(pagePath), src));
                    if (data is { Length: > 0 }) return data;
                }
            }
            catch (Exception) { }
        }
        return null;
    }

    internal static string PathDir(string p)
    {
        int slash = p.LastIndexOf('/');
        return slash < 0 ? "" : p[..(slash + 1)];
    }

    /// <summary>Join a zip directory ("OEBPS/text/") and a relative href, normalising "." and "..".</summary>
    internal static string Resolve(string dir, string href)
    {
        href = Uri.UnescapeDataString(href.Split('#')[0]);
        if (href.StartsWith('/')) { dir = ""; href = href.TrimStart('/'); }
        var parts = new List<string>();
        foreach (var seg in (dir + href).Replace('\\', '/').Split('/'))
        {
            if (seg is "" or ".") continue;
            if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(seg);
        }
        return string.Join('/', parts);
    }
}
