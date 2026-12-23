using System.Text;
using System.Text.RegularExpressions;

namespace Folio.Formats.Mobi;

/// <summary>Turns KF8 raw markup into one chapter per reconstructed XHTML file, plus TOC.</summary>
internal static partial class Kf8Builder
{
    private sealed record Frag(long InsertPos, string AidText, long FileNum, long SeqNum, long StartPos, long Length);

    private sealed class Target
    {
        public int Part;
        public string Id = "";
        public bool AtStart;
    }

    public static (List<string> Chapters, List<TocEntry> Toc) Build(PalmDatabase db, MobiHeader h, byte[] raw, int firstImage)
    {
        // All string work happens on a Latin-1 view of the bytes so offsets are byte offsets.
        string rawText = Encoding.Latin1.GetString(raw);

        // ---- flows (FDST); flow 0 is the XHTML text, the others are CSS / SVG pieces
        var flowStarts = new List<int> { 0 };
        if (h.Fdst >= 0 && db.Has(h.Fdst))
        {
            var f = db.Record(h.Fdst);
            if (f.Length >= 12 && f[0] == 'F' && f[1] == 'D' && f[2] == 'S' && f[3] == 'T')
            {
                int count = (int)MobiHeader.U32(f, 8);
                for (int j = 1; j < count && 12 + 8 * j + 4 <= f.Length; j++)
                {
                    long st = MobiHeader.U32(f, 12 + 8 * j);
                    flowStarts.Add((int)Math.Clamp(st, flowStarts[^1], rawText.Length));
                }
            }
        }
        flowStarts.Add(rawText.Length);
        string Flow(int j) => j >= 0 && j + 1 < flowStarts.Count ? rawText[flowStarts[j]..flowStarts[j + 1]] : "";
        int flow0End = flowStarts[1];
        string text = rawText[..flow0End];

        // ---- skeleton + fragment tables
        var frags = new List<Frag>();
        var parts = new List<string>();
        var ranges = new List<(long Start, long End)>();
        try
        {
            var (fragEntries, fragCncx) = MobiIndex.Read(db, h.Frag);
            foreach (var e in fragEntries)
            {
                long.TryParse(e.TextAscii, out long ins);
                long cOff = e.Tag(2);
                string aid = cOff >= 0 && fragCncx.TryGetValue((int)cOff, out var a) ? Encoding.Latin1.GetString(a) : "";
                frags.Add(new Frag(ins, aid, e.Tag(3, 0, 0), e.Tag(4, 0, 0), e.Tag(6, 0, 0), e.Tag(6, 1, 0)));
            }

            var (skelEntries, _) = MobiIndex.Read(db, h.Skel);
            int fragPtr = 0;
            foreach (var e in skelEntries)
            {
                int fragCount = (int)e.Tag(1, 0, 0);
                int skelPos = (int)Math.Clamp(e.Tag(6, 0, 0), 0, text.Length);
                int skelLen = (int)Math.Clamp(e.Tag(6, 1, 0), 0, text.Length - skelPos);
                int basePtr = skelPos + skelLen;
                var skeleton = new StringBuilder(text, skelPos, skelLen, skelLen * 4 + 16);
                for (int i = 0; i < fragCount && fragPtr < frags.Count; i++, fragPtr++)
                {
                    var fr = frags[fragPtr];
                    int len = (int)Math.Clamp(fr.Length, 0, text.Length - basePtr);
                    string slice = text.Substring(basePtr, len);
                    int insertPos = (int)Math.Clamp(fr.InsertPos - skelPos, 0, skeleton.Length);
                    insertPos = FixInsertPos(skeleton, insertPos, fr);
                    if (insertPos + skelPos != fr.InsertPos)
                        frags[fragPtr] = fr with { InsertPos = insertPos + skelPos };
                    skeleton.Insert(insertPos, slice);
                    basePtr += len;
                }
                parts.Add(skeleton.ToString());
                ranges.Add((skelPos, basePtr));
            }
        }
        catch (InvalidDataException)
        {
            parts.Clear();
            ranges.Clear();
        }
        if (parts.Count == 0)
        {
            parts.Add(text);
            ranges.Add((0, text.Length));
        }

        // ---- resolve link / TOC targets (on original offsets, before anything is inserted)
        var anchors = new List<Dictionary<int, string>>();
        var bodyStarts = new int[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            anchors.Add(new Dictionary<int, string>());
            var bm = HtmlUtil.BodyOpenRx().Match(parts[i]);
            bodyStarts[i] = bm.Success ? bm.Index + bm.Length : 0;
        }
        var resolved = new Dictionary<long, Target?>();

        Target? Resolve(long pos)
        {
            if (resolved.TryGetValue(pos, out var t)) return t;
            t = ResolveCore(pos);
            resolved[pos] = t;
            return t;
        }

        Target? ResolveCore(long pos)
        {
            int pi = -1;
            for (int i = 0; i < ranges.Count; i++)
                if (pos >= ranges[i].Start && pos < ranges[i].End) { pi = i; break; }
            if (pi < 0) return null;
            string s = parts[pi];
            int npos = (int)Math.Min(pos - ranges[pi].Start, s.Length);
            int bodyStart = bodyStarts[pi];
            int insertPos;
            if (npos < bodyStart)
            {
                insertPos = bodyStart;
            }
            else
            {
                int tagStart = -1;
                if (npos < s.Length && s[npos] == '<') tagStart = npos;
                else if (npos > 0)
                {
                    int prev = s.LastIndexOfAny(['<', '>'], npos - 1);
                    if (prev >= 0 && s[prev] == '<') tagStart = prev;
                }
                if (tagStart >= 0)
                {
                    int tagEnd = s.IndexOf('>', tagStart);
                    if (tagEnd < 0) tagEnd = s.Length - 1;
                    string tag = s.Substring(tagStart, tagEnd - tagStart + 1);
                    if (!tag.StartsWith("</", StringComparison.Ordinal))
                    {
                        var im = IdInTagRx().Match(tag);
                        if (im.Success && im.Groups[1].Value.Length > 0)
                            return new Target { Part = pi, Id = im.Groups[1].Value, AtStart = OnlyTagsBetween(s, bodyStart, tagStart) };
                    }
                    insertPos = tagStart == npos ? npos : tagEnd + 1;
                }
                else
                {
                    insertPos = npos;
                }
                while (insertPos < s.Length && (s[insertPos] & 0xC0) == 0x80) insertPos++;
            }

            if (!anchors[pi].TryGetValue(insertPos, out var id))
            {
                id = $"filepos{pos}";
                anchors[pi][insertPos] = id;
            }
            return new Target { Part = pi, Id = id, AtStart = OnlyTagsBetween(s, bodyStart, insertPos) };
        }

        long FragPos(long fid, long off) =>
            fid >= 0 && fid < frags.Count ? frags[(int)fid].InsertPos + off : -1;

        // TOC targets
        List<NcxEntry> ncx;
        try { ncx = NcxEntry.Read(db, h); }
        catch (Exception) { ncx = new List<NcxEntry>(); }
        var tocTargets = new List<(string Label, Target? T)>();
        foreach (var e in ncx)
        {
            long pos = e.Fid >= 0 ? FragPos(e.Fid, e.Off) : e.Pos;
            tocTargets.Add((e.Label.Length > 0 ? e.Label : "Untitled", pos >= 0 ? Resolve(pos) : null));
        }

        // Link targets
        var linkIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in parts)
            foreach (Match m in PosFidRx().Matches(part))
            {
                string key = m.Groups[1].Value + ":" + m.Groups[2].Value;
                if (linkIds.ContainsKey(key)) continue;
                long fid = Base32.Decode(m.Groups[1].ValueSpan), off = Base32.Decode(m.Groups[2].ValueSpan);
                var t = fid >= 0 && off >= 0 ? Resolve(FragPos(fid, off)) : null;
                linkIds[key] = t != null ? "#" + t.Id : "#";
            }

        // ---- rewrite parts and decode
        var chapters = new List<string>(parts.Count);
        var encoding = h.Encoding;
        for (int i = 0; i < parts.Count; i++)
        {
            string s = HtmlUtil.InsertAt(parts[i], anchors[i].Select(kv => (kv.Key, $"<a id=\"{kv.Value}\"></a>")));
            s = PosFidRx().Replace(s, m => linkIds.TryGetValue(m.Groups[1].Value + ":" + m.Groups[2].Value, out var href) ? href : "#");
            s = SvgFlowImgRx().Replace(s, m => InlineSvgFlow(Flow((int)Base32.Decode(m.Groups[1].ValueSpan))) ?? m.Value);
            s = EmbedRx().Replace(s, m =>
            {
                long n = Base32.Decode(m.Groups[1].ValueSpan);
                return n > 0 ? MobiDocument.ImageName(db, firstImage, (int)n) : m.Value;
            });
            chapters.Add(encoding.GetString(Encoding.Latin1.GetBytes(s)));
        }

        var toc = new List<TocEntry>();
        foreach (var (label, t) in tocTargets)
            if (t != null)
                toc.Add(new TocEntry(label, t.Part, t.AtStart ? null : t.Id));
        return (chapters, toc);
    }

    /// <summary>
    /// Replacement for an <c>&lt;img src="kindle:flow:N?mime=image/svg+xml"&gt;</c> tag: a plain &lt;img&gt; when the SVG
    /// just wraps one raster image (typical cover pages), otherwise the inline SVG markup.
    /// </summary>
    private static string? InlineSvgFlow(string flow)
    {
        int svg = flow.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        if (svg < 0) return null;
        var images = SvgImageHrefRx().Matches(flow);
        if (images.Count == 1)
            return $"<img src=\"{images[0].Groups[1].Value}\" alt=\"\"/>";
        return flow[svg..];
    }

    /// <summary>Port of KindleUnpack's corrupt-insert-position repair.</summary>
    private static int FixInsertPos(StringBuilder skeleton, int insertPos, Frag fr)
    {
        string sk = skeleton.ToString();
        string head = sk[..insertPos], tail = sk[insertPos..];
        bool broken = tail.IndexOf('>') < tail.IndexOf('<') || head.LastIndexOf('>') < head.LastIndexOf('<');
        if (!broken) return insertPos;
        string aid = fr.AidText.Length > 14 ? fr.AidText[12..^2] : "";
        if (aid.Length == 0) return insertPos;
        var m = Regex.Match(sk, "<[^>]*\\said\\s*=\\s*['\"]" + Regex.Escape(aid) + "['\"][^>]*>", RegexOptions.IgnoreCase);
        if (!m.Success) return insertPos;
        int ep = sk.IndexOf('>', m.Index + 1);
        if (ep < 0) return insertPos;
        return (int)Math.Clamp(ep + 1 + fr.StartPos, 0, sk.Length);
    }

    /// <summary>True when there is no text (only tags and whitespace) between <paramref name="from"/> and <paramref name="to"/>.</summary>
    private static bool OnlyTagsBetween(string s, int from, int to)
    {
        bool inTag = false;
        for (int i = from; i < to && i < s.Length; i++)
        {
            char c = s[i];
            if (inTag) { if (c == '>') inTag = false; continue; }
            if (c == '<')
            {
                // An image is visible content.
                if (string.Compare(s, i, "<img", 0, 4, StringComparison.OrdinalIgnoreCase) == 0) return false;
                inTag = true;
                continue;
            }
            if (!char.IsWhiteSpace(c)) return false;
        }
        return true;
    }

    [GeneratedRegex(@"<img\b[^>]*?\bsrc\s*=\s*[""']kindle:flow:([0-9A-V]+)\?mime=image/svg\+xml[""'][^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex SvgFlowImgRx();

    [GeneratedRegex(@"<image\b[^>]*?\bhref\s*=\s*[""'](kindle:embed:[0-9A-V]+[^""']*)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex SvgImageHrefRx();

    [GeneratedRegex(@"\s(?:id|name)\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex IdInTagRx();

    [GeneratedRegex(@"kindle:pos:fid:([0-9A-V]+):off:([0-9A-V]+)[^""'\s>]*")]
    private static partial Regex PosFidRx();

    [GeneratedRegex(@"kindle:embed:([0-9A-V]+)(?:\?mime=[^""'\)\s>]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex EmbedRx();
}
