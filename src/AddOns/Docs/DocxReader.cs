using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace Folio.Formats;

/// <summary>Word (.docx) → HTML: headings, lists, tables, bold / italic / underline, notes and images.</summary>
sealed class DocxReader
{
    readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _targets = new();                   // relationship id → file
    readonly Dictionary<string, int> _headings = new();                     // style id → heading level
    readonly Dictionary<(string num, int level), (bool bullet, int start)> _lists = new();
    readonly Dictionary<(string num, int level), int> _numbers = new();     // last number used
    readonly List<(string kind, string id)> _notes = new();
    readonly StringBuilder _html = new();

    public BookMeta Meta { get; }
    public string Html { get; }

    public DocxReader(byte[] data)
    {
        using (var zip = new ZipArchive(new MemoryStream(data)))
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith('/')) continue;
                using var s = e.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                _files[e.FullName.Replace('\\', '/')] = ms.ToArray();
            }
        var body = Xml("word/document.xml")?.Elements().FirstOrDefault(e => e.Name.LocalName == "body")
                   ?? throw new InvalidDataException("word/document.xml is missing");
        ReadStyles();
        ReadLists();
        foreach (var r in Xml("word/_rels/document.xml.rels")?.Elements() ?? [])
            if (Attr(r, "Id") is { } id && Attr(r, "Target") is { } target && Attr(r, "TargetMode") != "External")
                _targets[id] = target.StartsWith('/') ? target[1..] : "word/" + target;

        foreach (var e in body.Elements()) Block(e);
        for (int i = 0; i < _notes.Count; i++) // a note can contain another one
        {
            if (i == 0) _html.Append("<hr/>");
            var (kind, id) = _notes[i];
            var note = Xml($"word/{kind}s.xml")?.Elements().FirstOrDefault(n => Attr(n, "id") == id);
            if (note == null) continue;
            _html.Append($"<p>[{i + 1}]</p>");
            foreach (var e in note.Elements()) Block(e);
        }
        Html = _html.ToString();

        var core = Xml("docProps/core.xml");
        string? Core(string name) => core?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } v ? v : null;
        Meta = new BookMeta(Title: Core("title"), Creator: Core("creator"), Description: Core("description"), Language: Core("language"),
            Tags: [Core("category") ?? "", Core("keywords") ?? ""]);
    }

    public byte[]? Image(string src) => _files.GetValueOrDefault(src);

    XElement? Xml(string name) => _files.TryGetValue(name, out var data) ? Ebooks.LoadXml(data).Root : null;

    static string? Attr(XElement? e, string name) => e?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
    static XElement? Child(XElement? e, string name) => e?.Elements().FirstOrDefault(c => c.Name.LocalName == name);
    /// <summary>A switch such as &lt;w:b/&gt;: present, and not turned off.</summary>
    static bool On(XElement? props, string name) => Child(props, name) is { } e && Attr(e, "val") is not ("0" or "false" or "off" or "none");

    void ReadStyles()
    {
        var styles = (Xml("word/styles.xml")?.Elements() ?? []).Where(e => e.Name.LocalName == "style" && Attr(e, "styleId") != null)
            .DistinctBy(e => Attr(e, "styleId")).ToDictionary(e => Attr(e, "styleId")!);
        foreach (var (id, style) in styles)
        {
            // the names of the built-in styles are English in every language of Word
            var s = style;
            for (int depth = 0; s != null && depth < 10; depth++, s = styles.GetValueOrDefault(Attr(Child(s, "basedOn"), "val") ?? ""))
            {
                var name = Attr(Child(s, "name"), "val")?.ToLowerInvariant() ?? "";
                int level = name == "title" ? 1
                    : name.StartsWith("heading ") && int.TryParse(name.AsSpan(8), out int n) ? n
                    : int.TryParse(Attr(Child(Child(s, "pPr"), "outlineLvl"), "val"), out int o) && o < 9 ? o + 1 : 0;
                if (level == 0) continue;
                _headings[id] = Math.Min(level, 6);
                break;
            }
        }
    }

    void ReadLists()
    {
        var root = Xml("word/numbering.xml");
        if (root == null) return;
        var kinds = root.Elements().Where(e => e.Name.LocalName == "abstractNum").ToLookup(e => Attr(e, "abstractNumId"));
        foreach (var num in root.Elements().Where(e => e.Name.LocalName == "num"))
            foreach (var lvl in kinds[Attr(Child(num, "abstractNumId"), "val")].SelectMany(k => k.Elements()).Where(e => e.Name.LocalName == "lvl"))
                if (int.TryParse(Attr(lvl, "ilvl"), out int level) && Attr(num, "numId") is { } id)
                    _lists[(id, level)] = (Attr(Child(lvl, "numFmt"), "val") is "bullet" or "none",
                        int.TryParse(Attr(Child(lvl, "start"), "val"), out int start) ? start : 1);
    }

    void Block(XElement e)
    {
        switch (e.Name.LocalName)
        {
            case "p": Paragraph(e); break;
            case "tbl":
                foreach (var row in e.Elements().Where(r => r.Name.LocalName == "tr"))
                {
                    _html.Append("<p>");
                    bool first = true;
                    foreach (var cell in row.Descendants().Where(c => c.Name.LocalName == "tc"))
                    {
                        if (!first) _html.Append(" | ");
                        first = false;
                        foreach (var p in cell.Elements().Where(c => c.Name.LocalName == "p")) { Inline(p); _html.Append(' '); }
                    }
                    _html.Append("</p>\n");
                }
                break;
            case "sdt": case "sdtContent": case "ins": case "customXml": case "smartTag":
                foreach (var c in e.Elements()) Block(c);
                break;
        }
    }

    void Paragraph(XElement p)
    {
        var props = Child(p, "pPr");
        var style = Attr(Child(props, "pStyle"), "val") ?? "";
        if (_headings.TryGetValue(style, out int h))
        {
            _html.Append($"<h{h}>");
            Inline(p);
            _html.Append($"</h{h}>\n");
            return;
        }
        var numPr = Child(props, "numPr");
        int.TryParse(Attr(Child(numPr, "ilvl"), "val"), out int level);
        if (Attr(Child(numPr, "numId"), "val") is { } num && _lists.TryGetValue((num, level), out var list))
        {
            int n = _numbers.TryGetValue((num, level), out int last) ? last + 1 : list.start;
            _numbers[(num, level)] = n;
            foreach (var deeper in _numbers.Keys.Where(k => k.num == num && k.level > level).ToList()) _numbers.Remove(deeper);
            for (int i = 0; i < level; i++) _html.Append("<ul><li>");
            _html.Append(list.bullet ? "<ul><li>" : $"<ol start=\"{n}\"><li>");
            Inline(p);
            _html.Append(list.bullet ? "</li></ul>" : "</li></ol>");
            for (int i = 0; i < level; i++) _html.Append("</li></ul>");
            _html.Append('\n');
            return;
        }
        _html.Append("<p>");
        Inline(p);
        _html.Append("</p>\n");
    }

    void Inline(XElement parent)
    {
        foreach (var e in parent.Elements())
            switch (e.Name.LocalName)
            {
                case "r":
                    var f = Child(e, "rPr");
                    var tags = new List<string>();
                    if (On(f, "b")) tags.Add("b");
                    if (On(f, "i")) tags.Add("i");
                    if (On(f, "u")) tags.Add("u");
                    if (Attr(Child(f, "vertAlign"), "val") is { } v) { if (v == "superscript") tags.Add("sup"); else if (v == "subscript") tags.Add("sub"); }
                    if (On(f, "vanish")) break;
                    foreach (var t in tags) _html.Append($"<{t}>");
                    Inline(e);
                    foreach (var t in Enumerable.Reverse(tags)) _html.Append($"</{t}>");
                    break;
                case "t": _html.Append(WebUtility.HtmlEncode(e.Value)); break;
                case "tab": _html.Append(' '); break;
                case "br" or "cr": _html.Append(Attr(e, "type") == "page" ? " " : "<br/>"); break;
                case "noBreakHyphen": _html.Append('\u2011'); break;
                case "softHyphen": _html.Append('\u00AD'); break;
                case "footnoteReference" or "endnoteReference":
                    if (Attr(e, "id") is not { } id) break;
                    _notes.Add((e.Name.LocalName[..^9], id));
                    _html.Append($"[{_notes.Count}]");
                    break;
                case "blip" or "imagedata":
                    if ((Attr(e, "embed") ?? Attr(e, "id")) is { } rel && _targets.TryGetValue(rel, out var file))
                        _html.Append($"<img src=\"{WebUtility.HtmlEncode(Uri.EscapeDataString(file))}\"/>");
                    break;
                case "p": Block(e); break;  // inside a text box
                case "rPr" or "pPr" or "del" or "moveFrom" or "Fallback" or "instrText": break;
                default: Inline(e); break;  // links, fields, insertions, drawings...
            }
    }
}
