using System.Net;
using System.Text;

namespace Folio.Text;

/// <summary>
/// Tolerant HTML/XHTML tokenizer (like Python's HTMLParser): never throws on
/// broken markup, which ebooks have plenty of.
/// </summary>
public static class HtmlTokenizer
{
    public enum Kind { Text, Start, End }

    public readonly record struct Token(Kind Kind, string Name, string Text, Dictionary<string, string>? Attrs, bool SelfClosing)
    {
        public string? Attr(string name)
        {
            if (Attrs == null) return null;
            if (Attrs.TryGetValue(name, out var v)) return v;
            foreach (var (k, val) in Attrs)
            {
                int colon = k.LastIndexOf(':');
                if (colon >= 0 && k.AsSpan(colon + 1).Equals(name, StringComparison.Ordinal)) return val;
            }
            return null;
        }
    }

    public static IEnumerable<Token> Tokenize(string html)
    {
        int i = 0, n = html.Length;
        var text = new StringBuilder();
        while (i < n)
        {
            int lt = html.IndexOf('<', i);
            if (lt < 0)
            {
                text.Append(html, i, n - i);
                break;
            }
            if (lt > i) text.Append(html, i, lt - i);
            i = lt;
            if (i + 1 >= n) { text.Append('<'); i++; break; }
            char c = html[i + 1];

            if (html.AsSpan(i).StartsWith("<!--"))
            {
                int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
                continue;
            }
            if (html.AsSpan(i).StartsWith("<![CDATA["))
            {
                int end = html.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                int stop = end < 0 ? n : end;
                // CDATA is literal: escape so the entity decoding below leaves it alone
                text.Append(WebUtility.HtmlEncode(html.Substring(i + 9, stop - i - 9)));
                i = end < 0 ? n : end + 3;
                continue;
            }
            if (c is '!' or '?')
            {
                int end = html.IndexOf('>', i + 2);
                i = end < 0 ? n : end + 1;
                continue;
            }
            if (c == '/')
            {
                int j = i + 2;
                int start = j;
                while (j < n && !char.IsWhiteSpace(html[j]) && html[j] != '>') j++;
                if (j == start)
                {
                    text.Append("</");
                    i += 2;
                    continue;
                }
                string name = LocalName(html.Substring(start, j - start));
                int end = html.IndexOf('>', j);
                i = end < 0 ? n : end + 1;
                if (text.Length > 0) { yield return new Token(Kind.Text, "", Decode(text), null, false); text.Clear(); }
                yield return new Token(Kind.End, name, "", null, false);
                continue;
            }
            if (!char.IsLetter(c))
            {
                text.Append('<');
                i++;
                continue;
            }

            // start tag
            {
                int j = i + 1;
                int start = j;
                while (j < n && !char.IsWhiteSpace(html[j]) && html[j] != '>' && html[j] != '/') j++;
                string name = LocalName(html.Substring(start, j - start));
                Dictionary<string, string>? attrs = null;
                bool selfClosing = false;
                while (j < n)
                {
                    while (j < n && char.IsWhiteSpace(html[j])) j++;
                    if (j >= n) break;
                    if (html[j] == '>') { j++; break; }
                    if (html[j] == '/')
                    {
                        j++;
                        if (j < n && html[j] == '>') { selfClosing = true; j++; break; }
                        continue;
                    }
                    int an = j;
                    while (j < n && !char.IsWhiteSpace(html[j]) && html[j] != '=' && html[j] != '>' && !(html[j] == '/' && j + 1 < n && html[j + 1] == '>')) j++;
                    string aname = html.Substring(an, j - an).ToLowerInvariant();
                    while (j < n && char.IsWhiteSpace(html[j])) j++;
                    string aval = "";
                    if (j < n && html[j] == '=')
                    {
                        j++;
                        while (j < n && char.IsWhiteSpace(html[j])) j++;
                        if (j < n && (html[j] == '"' || html[j] == '\''))
                        {
                            char q = html[j];
                            int vend = html.IndexOf(q, j + 1);
                            if (vend < 0) vend = n;
                            aval = html.Substring(j + 1, vend - j - 1);
                            j = Math.Min(n, vend + 1);
                        }
                        else
                        {
                            int vs = j;
                            while (j < n && !char.IsWhiteSpace(html[j]) && html[j] != '>') j++;
                            aval = html.Substring(vs, j - vs);
                        }
                    }
                    if (aname.Length > 0)
                    {
                        attrs ??= new Dictionary<string, string>(StringComparer.Ordinal);
                        attrs.TryAdd(aname, WebUtility.HtmlDecode(aval));
                    }
                }
                i = j;
                if (text.Length > 0) { yield return new Token(Kind.Text, "", Decode(text), null, false); text.Clear(); }
                yield return new Token(Kind.Start, name, "", attrs, selfClosing);

                if (name is "script" or "style")
                {
                    if (selfClosing) continue;
                    // raw text: skip to the matching end tag
                    int end = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                    if (end < 0) { i = n; continue; }
                    i = end;
                }
            }
        }
        if (text.Length > 0) yield return new Token(Kind.Text, "", Decode(text), null, false);
    }

    static string Decode(StringBuilder sb)
    {
        var s = sb.ToString();
        return s.IndexOf('&') >= 0 ? WebUtility.HtmlDecode(s) : s;
    }

    static string LocalName(string name)
    {
        int colon = name.IndexOf(':');
        // keep prefixed kindle tags distinguishable, e.g. mbp:pagebreak -> pagebreak
        if (colon >= 0) name = name[(colon + 1)..];
        return name.ToLowerInvariant();
    }
}

/// <summary>HTML → <see cref="Document"/> (epy's HTMLtoLines, with a few improvements).</summary>
public static class HtmlToDocument
{
    static readonly HashSet<string> BlockTags = new(StringComparer.Ordinal)
    {
        "p", "div", "section", "article", "header", "footer", "aside", "nav", "main",
        "h1", "h2", "h3", "h4", "h5", "h6", "li", "ul", "ol", "dl", "dt", "dd",
        "blockquote", "pre", "table", "tr", "thead", "tbody", "tfoot", "caption",
        "figure", "figcaption", "center", "address", "hr", "body", "html", "pagebreak",
    };

    static readonly HashSet<string> HiddenTags = new(StringComparer.Ordinal) { "script", "style", "head", "noscript", "template" };

    public static Document Parse(string html)
    {
        var b = new DocumentBuilder();
        int hidden = 0, heading = 0, indent = 0, nav = 0, quotes = 0, pre = 0, bold = 0, italic = 0, underline = 0, code = 0;
        var supStack = new Stack<(int start, bool sup)>();
        var lists = new Stack<(int? next, int outer)>(); // open lists: next number (null = <ul>), items open around the list
        var items = new Stack<string?>(); // marker of each open <li>; null = dash

        b.KindProvider = () =>
        {
            if (heading > 0) return (BlockKind.Heading, 0);
            if (items.TryPop(out var marker))
            {
                b.Marker = marker;
                // later paragraphs of a numbered item line up under the first, without the number
                items.Push(marker == null ? null : new string(' ', marker.Length));
                return (BlockKind.Bullet, items.Count - 1 + indent);
            }
            if (indent > 0) return (BlockKind.Indent, indent - 1);
            return (BlockKind.Para, 0);
        };

        void UpdateStyle()
        {
            var s = TextStyle.None;
            if (bold > 0 || heading > 0) s |= TextStyle.Bold;
            if (italic > 0) s |= TextStyle.Italic;
            if (underline > 0) s |= TextStyle.Underline;
            if (code > 0) s |= TextStyle.Code;
            b.Style = s;
            b.Preformatted = pre > 0;
        }

        foreach (var t in HtmlTokenizer.Tokenize(html))
        {
            switch (t.Kind)
            {
                case HtmlTokenizer.Kind.Text:
                    if (hidden == 0) b.Text(t.Text);
                    break;

                case HtmlTokenizer.Kind.Start:
                {
                    string name = t.Name;
                    if (HiddenTags.Contains(name))
                    {
                        if (!t.SelfClosing) hidden++;
                        break;
                    }
                    var id = t.Attr("id");
                    if (id != null) b.Anchor(id);
                    if (name == "a" && t.Attr("name") is { } aname) b.Anchor(aname);
                    if (hidden > 0) break;

                    bool isHeading = name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6';
                    if (BlockTags.Contains(name)) BreakBlock(name);

                    if (isHeading) heading++;
                    else if (name is "blockquote" or "dd" or "dt") indent++;
                    else if (name == "q") b.Text(quotes++ % 2 == 0 ? "“" : "‘");
                    else if (name == "hr") b.Rule();
                    else if (name == "ul") lists.Push((null, items.Count));
                    else if (name == "nav") nav++;
                    // the EPUB spec hides the numbers of a table of contents (<nav>)
                    else if (name == "ol") lists.Push((nav > 0 ? null : int.TryParse(t.Attr("start"), out int first) ? first : 1, items.Count));
                    else if (name == "li")
                    {
                        CloseItems(); // </li> is optional
                        string? marker = null;
                        if (lists.TryPeek(out var list) && list.next is { } number)
                        {
                            if (int.TryParse(t.Attr("value"), out int value)) number = value;
                            marker = number + ".";
                            lists.Pop();
                            lists.Push((number + 1, list.outer));
                        }
                        items.Push(marker);
                    }
                    else if (name == "pre") pre++;
                    else if (name is "b" or "strong") bold++;
                    else if (name is "i" or "em" or "cite" or "dfn" or "var") italic++;
                    else if (name == "u" || name == "ins") underline++;
                    else if (name is "code" or "kbd" or "samp" or "tt") code++;
                    else if (name == "br" && pre > 0) b.Text("\n");
                    else if (name == "br") b.Break(gapAfter: false);
                    else if (name is "td" or "th")
                    {
                        if (b.HasText) b.Text(" ");
                    }
                    else if (name is "sup" or "sub") supStack.Push((b.Length, name == "sup"));
                    else if (name is "img" or "image")
                    {
                        var src = name == "img" ? t.Attr("src") : (t.Attr("href") ?? t.Attr("src"));
                        if (!string.IsNullOrEmpty(src)) b.Image(Uri.UnescapeDataString(src), t.Attr("alt"));
                    }

                    // void elements and <x/> close themselves
                    if (t.SelfClosing && !isHeading) CloseTag(name);
                    else if (t.SelfClosing && isHeading) { heading--; b.Break(); }
                    UpdateStyle();
                    break;
                }

                case HtmlTokenizer.Kind.End:
                    if (HiddenTags.Contains(t.Name))
                    {
                        if (hidden > 0) hidden--;
                        break;
                    }
                    if (hidden > 0) break;
                    CloseTag(t.Name);
                    UpdateStyle();
                    break;
            }
        }
        return b.Finish();

        // close the open items of the innermost list
        void CloseItems()
        {
            int keep = lists.TryPeek(out var list) ? list.outer : 0;
            while (items.Count > keep) items.Pop();
        }

        // a tag for each line of a <pre> does not cut it into several blocks
        void BreakBlock(string name)
        {
            if (pre == 0 || name == "pre") b.Break();
            else if (b.HasText && b.TextFrom(b.Length - 1) != "\n") b.Text("\n");
        }

        void CloseTag(string name)
        {
            bool isHeading = name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6';
            if (BlockTags.Contains(name)) BreakBlock(name);
            if (isHeading) heading = Math.Max(0, heading - 1);
            else if (name is "blockquote" or "dd" or "dt") indent = Math.Max(0, indent - 1);
            else if (name == "q")
            {
                if (quotes > 0) b.Text(--quotes % 2 == 0 ? "”" : "’");
            }
            else if (name is "ul" or "ol")
            {
                CloseItems();
                lists.TryPop(out _);
            }
            else if (name == "li") CloseItems();
            else if (name == "nav") nav = Math.Max(0, nav - 1);
            else if (name == "pre") pre = Math.Max(0, pre - 1);
            else if (name is "b" or "strong") bold = Math.Max(0, bold - 1);
            else if (name is "i" or "em" or "cite" or "dfn" or "var") italic = Math.Max(0, italic - 1);
            else if (name == "u" || name == "ins") underline = Math.Max(0, underline - 1);
            else if (name is "code" or "kbd" or "samp" or "tt") code = Math.Max(0, code - 1);
            else if (name is "sup" or "sub")
            {
                if (supStack.Count > 0)
                {
                    var (start, sup) = supStack.Pop();
                    Script(b, start, sup);
                }
            }
        }
    }

    const string SupFrom = "0123456789+-=()ni";
    const string SupTo = "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾ⁿⁱ";
    const string SubFrom = "0123456789+-=()";
    const string SubTo = "₀₁₂₃₄₅₆₇₈₉₊₋₌₍₎";

    /// <summary>Superscript / subscript: Unicode digits when possible, else ^{...} / _{...} like epy.</summary>
    public static void Script(DocumentBuilder b, int start, bool sup)
    {
        string inner = b.TextFrom(start);
        if (inner.Length == 0) return;
        string from = sup ? SupFrom : SubFrom, to = sup ? SupTo : SubTo;
        var sb = new StringBuilder(inner.Length);
        bool ok = inner.Length <= 6;
        foreach (char c in inner)
        {
            int k = from.IndexOf(c);
            if (k < 0) { ok = false; break; }
            sb.Append(to[k]);
        }
        b.ReplaceFrom(start, ok ? sb.ToString() : (sup ? "^{" : "_{") + inner + "}");
    }
}
