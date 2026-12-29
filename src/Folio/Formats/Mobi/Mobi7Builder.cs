using System.Text;
using System.Text.RegularExpressions;

namespace Folio.Formats.Mobi;

/// <summary>Turns MOBI6/7 raw markup (one big HTML document) into chapters + TOC.</summary>
internal static class Mobi7Builder
{
    public static (List<string> Chapters, List<TocEntry> Toc) Build(PalmDatabase db, MobiHeader h, byte[] raw, int firstImage)
    {
        bool utf8 = h.Codepage == 65001;
        // Work on a Latin-1 view so that string offsets equal byte offsets.
        string s = Encoding.Latin1.GetString(raw);

        List<NcxEntry> ncx;
        try { ncx = NcxEntry.Read(db, h); }
        catch (Exception) { ncx = new List<NcxEntry>(); }

        // 1. Collect every byte position that is a link target and insert an anchor there.
        var positions = new HashSet<int>();
        foreach (Match m in FileposTargetRx.Matches(s))
            if (int.TryParse(m.Groups[1].ValueSpan, out int p)) positions.Add(p);
        foreach (var e in ncx)
            if (e.Pos > 0 && e.Pos <= s.Length) positions.Add((int)e.Pos);

        var anchors = new SortedDictionary<int, StringBuilder>();
        foreach (int p in positions)
        {
            if (p <= 0 || p > s.Length) continue;
            int ip = HtmlUtil.AdjustInsertPosition(s, p, utf8);
            if (!anchors.TryGetValue(ip, out var sb)) anchors[ip] = sb = new StringBuilder();
            sb.Append("<a id=\"filepos").Append(p).Append("\"></a>");
        }
        s = HtmlUtil.InsertAt(s, anchors.Select(kv => (kv.Key, kv.Value.ToString())));

        // 2. Links: <a filepos=123> -> <a href="#filepos123">
        s = FileposLinkRx.Replace(s, m => $"<a{m.Groups[1].Value}href=\"#filepos{m.Groups[2].Value}\"{m.Groups[3].Value}>");

        s = EmptyAnchorRx.Replace(s, "");

        // 3. Images: recindex -> src
        s = ImgTagRx.Replace(s, m =>
        {
            string tag = m.Value;
            var rm = RecIndexRx.Match(tag);
            if (!rm.Success || !int.TryParse(rm.Groups[1].ValueSpan, out int n)) return tag;
            string src = $"src=\"{MobiDocument.ImageName(db, firstImage, n)}\"";
            tag = SrcAttrRx.Replace(tag, "");
            return RecIndexRx.Replace(tag, src, 1);
        });

        string html = h.Encoding.GetString(Encoding.Latin1.GetBytes(s));

        // 4. Split the body on page breaks.
        string body = HtmlUtil.ExtractBody(html);
        var chunks = PageBreakRx.Split(body);
        var chapters = new List<string>();
        string pending = "";
        foreach (var chunk in chunks)
        {
            string c = pending + chunk;
            if (HtmlUtil.IsVisuallyEmpty(c))
            {
                pending = c;
                continue;
            }
            chapters.Add(c);
            pending = "";
        }
        if (pending.Length > 0 && HtmlUtil.HasId(pending))
        {
            if (chapters.Count > 0) chapters[^1] += pending;
            else chapters.Add(pending);
        }
        if (chapters.Count == 0) chapters.Add(body);
        for (int i = 0; i < chapters.Count; i++)
            chapters[i] = HtmlUtil.Wrap(chapters[i]);

        // 5. TOC
        var idToChapter = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < chapters.Count; i++)
            foreach (Match m in FileposIdRx.Matches(chapters[i]))
                idToChapter.TryAdd(m.Groups[1].Value, i);

        var toc = new List<TocEntry>();
        foreach (var e in ncx)
        {
            string label = e.Label.Length > 0 ? e.Label : "Untitled";
            if (e.Pos <= 0)
            {
                toc.Add(new TocEntry(label, 0, null));
                continue;
            }
            string id = $"filepos{e.Pos}";
            if (idToChapter.TryGetValue(id, out int ch))
                toc.Add(new TocEntry(label, ch, id));
        }
        return (chapters, toc);
    }

    static readonly Regex FileposTargetRx = new(@"<[^<>]+filepos=['""]?0*(\d+)[^<>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex FileposLinkRx = new(@"<a([^>]*?)filepos=['""]?0*(\d+)['""]?([^>]*?)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex EmptyAnchorRx = new(@"<a\s*/>|<a\s*>\s*</a>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex ImgTagRx = new(@"<img\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex RecIndexRx = new(@"\brecindex\s*=\s*['""]?0*(\d+)['""]?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex SrcAttrRx = new(@"\ssrc\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex PageBreakRx = new(@"</?mbp:pagebreak\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex FileposIdRx = new(@"\bid=""(filepos\d+)""");
}

internal static class HtmlUtil
{
    /// <summary>
    /// Moves an insertion point out of a tag (to just after its '&gt;') and off a UTF-8 continuation byte.
    /// <paramref name="s"/> is a Latin-1 view of the raw bytes.
    /// </summary>
    public static int AdjustInsertPosition(string s, int p, bool utf8)
    {
        if (p >= s.Length) return s.Length;
        if (s[p] != '<' && p > 0)
        {
            int prev = s.LastIndexOfAny(['<', '>'], p - 1);
            if (prev >= 0 && s[prev] == '<')
            {
                int gt = s.IndexOf('>', p);
                p = gt < 0 ? s.Length : gt + 1;
            }
        }
        if (utf8)
            while (p < s.Length && (s[p] & 0xC0) == 0x80) p++;
        return p;
    }

    /// <summary>Inserts strings at the given (ascending, distinct) offsets.</summary>
    public static string InsertAt(string s, IEnumerable<(int Pos, string Text)> inserts)
    {
        var sb = new StringBuilder(s.Length + 1024);
        int last = 0;
        foreach (var (pos, text) in inserts.OrderBy(i => i.Pos))
        {
            int p = Math.Clamp(pos, last, s.Length);
            sb.Append(s, last, p - last).Append(text);
            last = p;
        }
        sb.Append(s, last, s.Length - last);
        return sb.ToString();
    }

    public static string ExtractBody(string html)
    {
        var m = BodyOpenRx.Match(html);
        int start = m.Success ? m.Index + m.Length : 0;
        int end = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
        if (end < start)
        {
            end = html.LastIndexOf("</html", StringComparison.OrdinalIgnoreCase);
            if (end < start) end = html.Length;
        }
        if (!m.Success)
        {
            // No body tag: drop a leading <html><head>...</head> if present.
            int headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (headEnd >= 0 && headEnd < end) start = headEnd + 7;
            else
            {
                var hm = HtmlOpenRx.Match(html);
                if (hm.Success && hm.Index + hm.Length <= end) start = hm.Index + hm.Length;
            }
        }
        return html.Substring(start, end - start);
    }

    public static string Wrap(string body) =>
        "<html><head><meta charset=\"utf-8\"/></head><body>" + body + "</body></html>";

    public static bool IsVisuallyEmpty(string html)
    {
        if (MediaRx.IsMatch(html)) return false;
        string text = TagRx.Replace(html, "");
        foreach (char c in System.Net.WebUtility.HtmlDecode(text))
            if (!char.IsWhiteSpace(c) && c != '\u00A0' && c != '\u200B' && c != '\uFEFF') return false;
        return true;
    }

    public static bool HasId(string html) => IdAttrRx.IsMatch(html);

    public static readonly Regex BodyOpenRx = new(@"<body\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex HtmlOpenRx = new(@"<html\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex MediaRx = new(@"<(img|svg|image|object|hr)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex TagRx = new(@"<[^>]*>");

    static readonly Regex IdAttrRx = new(@"\s(id|name)\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
