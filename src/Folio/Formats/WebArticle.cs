using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Folio.Text;

namespace Folio.Formats;

/// <summary>
/// The article of a web page without menus, banners, share buttons, related links and comments.
/// A small version of Mozilla Readability: remove the parts that are never the article, score the
/// containers by their paragraphs, take the best one, then remove the link boxes inside it.
/// </summary>
public static partial class WebArticle
{
    /// <summary>Less text than this is not an article (same limit as Readability).</summary>
    const int MinText = 500;

    /// <summary>The article as HTML (the whole page when no article is found), its title and its author.</summary>
    public static (string Html, string? Title, string? Author) Extract(string html)
    {
        var page = BuildTree(html);
        string? author = FindAuthor(page, html), title = FindTitle(page);
        // the class names can mislead: the second try ignores them
        foreach (bool byName in new[] { true, false })
        {
            var root = BuildTree(html);
            RemoveJunk(root, byName);
            var article = Grab(root);
            if (article == null) continue;
            RemoveLinkBoxes(article);
            if (TextOf(article).Length < MinText) continue;
            if (title != null && !article.Descendants("h1").Any()) article.AddFirst(new XElement("h1", title));
            return (Write(article), title, author);
        }
        return (html, title, author);
    }

    public static BookMeta ReadMeta(string html)
    {
        var page = BuildTree(html);
        return new BookMeta(Title: FindTitle(page), Creator: FindAuthor(page, html));
    }

    // ------------------------------------------------------------------ tree
    static readonly HashSet<string> Void = ["area", "base", "br", "col", "embed", "hr", "img", "image", "input", "link", "meta", "param", "source", "track", "wbr"];

    static readonly HashSet<string> Block =
    [
        "html", "body", "address", "article", "aside", "blockquote", "details", "dialog", "div", "dl", "dt", "dd", "fieldset", "figcaption",
        "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "main", "nav", "ol", "p", "pre", "section",
        "table", "thead", "tbody", "tfoot", "tr", "td", "th", "caption", "ul",
    ];

    static readonly HashSet<string> Attributes =
    [
        "id", "class", "role", "style", "hidden", "aria-hidden", "aria-modal", "href", "src", "srcset", "data-src", "data-original",
        "data-lazy-src", "data-srcset", "alt", "name", "property", "content", "rel", "itemprop", "start", "value",
    ];

    static XElement BuildTree(string html)
    {
        var root = new XElement("div");
        var open = root;
        foreach (var t in HtmlTokenizer.Tokenize(html))
        {
            if (t.Kind == HtmlTokenizer.Kind.Text)
            {
                open.Add(t.Text);
                continue;
            }
            string name = XmlConvert.EncodeLocalName(t.Name)!;
            if (t.Kind == HtmlTokenizer.Kind.End)
            {
                // a stray </b> must not close the blocks around it
                var match = open.AncestorsAndSelf().TakeWhile(e => e != root)
                    .TakeWhile(e => e.Name == name || Block.Contains(name) || !IsBlock(e)).FirstOrDefault(e => e.Name == name);
                if (match != null) open = match.Parent!;
                continue;
            }
            // end tags that HTML lets the author omit
            if (Block.Contains(name)) CloseOpen(["p"], Block);
            if (name == "li") CloseOpen(["li"], ["ul", "ol"]);
            else if (name is "dt" or "dd") CloseOpen(["dt", "dd"], ["dl"]);
            else if (name is "td" or "th") CloseOpen(["td", "th"], ["tr", "table"]);
            else if (name == "tr") CloseOpen(["tr"], ["table"]);

            var node = new XElement(name);
            foreach (var (key, value) in t.Attrs ?? [])
                if (Attributes.Contains(key)) node.SetAttributeValue(key, value);
            open.Add(node);
            if (!t.SelfClosing && !Void.Contains(name)) open = node;
        }
        return root;

        void CloseOpen(HashSet<string> names, HashSet<string> limit)
        {
            foreach (var e in open.AncestorsAndSelf().TakeWhile(e => e != root))
            {
                if (names.Contains(e.Name.LocalName)) { open = e.Parent!; return; }
                if (limit.Contains(e.Name.LocalName)) return;
            }
        }
    }

    static string Write(XElement e)
    {
        var sb = new StringBuilder();
        using (var w = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true, CheckCharacters = false, NewLineHandling = NewLineHandling.None }))
            e.Save(w);
        return sb.ToString();
    }

    static string Attr(XElement e, string name) => e.Attribute(name)?.Value ?? "";
    static bool IsBlock(XElement e) => Block.Contains(e.Name.LocalName);
    static bool IsHeading(XElement e) => e.Name.LocalName is ['h', >= '1' and <= '6'];
    static bool Inside(XElement e, params string[] names) => e.Ancestors().Any(a => names.Contains(a.Name.LocalName));
    static string TextOf(XElement e) => SpaceRx().Replace(e.Value, " ").Trim();

    /// <summary>Share of the text that is in links. Links inside the page (footnotes) count less.</summary>
    static double LinkDensity(XElement e)
    {
        int length = TextOf(e).Length;
        return length == 0 ? 0 : e.Descendants("a").Sum(a => TextOf(a).Length * (Attr(a, "href").StartsWith('#') ? 0.3 : 1)) / length;
    }

    // ------------------------------------------------------------------ junk
    static void RemoveJunk(XElement root, bool byName)
    {
        // lazy images: the real image is in <noscript>, next to a placeholder
        foreach (var no in root.Descendants("noscript").ToList())
        {
            var images = no.Descendants("img").ToList();
            if (images.Count == 0 || TextOf(no).Length > 0) continue;
            if (no.ElementsBeforeSelf().LastOrDefault() is { } before && before.Name == "img") before.Remove();
            no.ReplaceWith(images);
        }
        foreach (var img in root.Descendants("img"))
        {
            string src = Attr(img, "src");
            if (src.Length > 0 && !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var real = new[] { "data-src", "data-lazy-src", "data-original", "data-srcset", "srcset" }.Select(n => Attr(img, n).Trim()).FirstOrDefault(v => v.Length > 0);
            if (real != null) img.SetAttributeValue("src", real.Split(' ', 2)[0]);
        }
        foreach (var e in root.Descendants().ToList())
            if (e.Parent != null && e.Ancestors().Last() == root && IsJunk(e, byName)) e.Remove();
    }

    static bool IsJunk(XElement e, bool byName)
    {
        switch (e.Name.LocalName)
        {
            case "head" or "script" or "style" or "noscript" or "template" or "nav" or "dialog" or "iframe" or "object" or "svg"
                or "input" or "select" or "textarea":
                return true;
            case "button": return !e.Ancestors().Any(IsHeading); // the question of a FAQ can be a button
            case "footer": return !Inside(e, "blockquote");      // there it is the source of the quote
            case "form": return TextOf(e).Length < MinText;      // old pages are one big form
            case "html" or "body" or "main" or "pre" or "code": return false;
        }
        if (Inside(e, "pre", "code")) return false;
        if (e.Attribute("hidden") != null || Attr(e, "aria-hidden") == "true" && !Inside(e, "td") || HiddenRx().IsMatch(Attr(e, "style"))) return true;
        if (Attr(e, "aria-modal") == "true" || Attr(e, "role") is "navigation" or "menu" or "menubar" or "dialog" or "alertdialog" or "complementary" or "contentinfo") return true;
        if (IsSideText(e)) return false;
        return byName && !IsHeading(e) && JunkNameRx().IsMatch(Attr(e, "class") + " " + Attr(e, "id"))
            && !e.Descendants().Any(d => d.Name == "h1" || d.Name == "main"); // a wrapper of the page
    }

    /// <summary>A long side text without links is a part of the article.</summary>
    static bool IsSideText(XElement e) => e.Name == "aside" && TextOf(e).Length >= MinText && LinkDensity(e) < 0.1;

    /// <summary>Remove the boxes of links inside the article.</summary>
    static void RemoveLinkBoxes(XElement article)
    {
        foreach (var e in article.Descendants().Where(e => e.Name.LocalName is "div" or "aside").Reverse().ToList())
        {
            if (Inside(e, "table", "figure", "li", "pre", "code") || e.Descendants().Any(d => d.Name.LocalName is "table" or "pre")) continue;
            int length = TextOf(e).Length;
            int headings = e.Descendants().Where(IsHeading).Sum(h => TextOf(h).Length);
            if (length == 0 || headings >= 0.9 * length) continue; // images, a heading
            // a list in columns is article text, a list with its own heading is a box ("Contents", "Read more")
            if (headings == 0 && e.Descendants("li").Where(li => !Inside(li, "li")).Sum(li => TextOf(li).Length) >= 0.9 * length) continue;
            if (LinkDensity(e) > 0.5) e.Remove();
        }
    }

    // --------------------------------------------------------------- scoring
    /// <summary>The container with the best paragraphs and its siblings that belong to it, or null.</summary>
    static XElement? Grab(XElement root)
    {
        var scores = new Dictionary<XElement, double>();
        foreach (var e in root.Descendants())
        {
            bool paragraph = e.Name.LocalName is "p" or "pre" or "td" or "section" || IsHeading(e) && e.Name != "h1"
                || e.Name == "div" && !e.Descendants().Any(IsBlock);
            if (!paragraph) continue;
            var text = TextOf(e);
            if (text.Length < 25) continue;
            double points = 2 + text.Count(c => c is ',' or '،' or '、' or '，') + Math.Min(text.Length / 100, 3);
            int level = 0;
            foreach (var up in e.Ancestors().Where(a => a != root).Take(5))
            {
                scores.TryAdd(up, up.Name.LocalName switch
                {
                    "div" or "article" or "main" => 5,
                    "pre" or "td" or "blockquote" => 3,
                    "ol" or "ul" or "dl" or "dd" or "dt" or "li" or "form" or "address" => -3,
                    _ => 0,
                });
                scores[up] += points / (level == 0 ? 1 : level == 1 ? 2 : level * 3);
                level++;
            }
        }
        if (scores.Count == 0) return null;
        foreach (var e in scores.Keys.ToList()) scores[e] *= 1 - LinkDensity(e);

        var ranked = scores.OrderByDescending(s => s.Value).Take(5).ToList();
        var top = ranked[0].Key;
        // an article in several sections: three more good containers have a common parent
        var rivals = ranked.Skip(1).Where(r => r.Value >= 0.75 * ranked[0].Value).Select(r => r.Key).ToList();
        if (rivals.Count >= 3)
            top = top.Ancestors().FirstOrDefault(a => a != root && a.Name != "body" && rivals.Count(r => r.Ancestors().Contains(a)) >= 3) ?? top;

        // a parent with a better score has more of the text
        double last = scores.GetValueOrDefault(top), floor = last / 3;
        foreach (var up in top.Ancestors().TakeWhile(a => a != root && a.Name != "body"))
        {
            if (!scores.TryGetValue(up, out double score)) continue;
            if (score < floor) break;
            if (score > last) { top = up; break; }
            last = score;
        }
        while (top.Parent is { } only && only != root && only.Name != "body" && only.Elements().Count() == 1) top = only;

        if (top.Name.LocalName is "body" or "html" || top.Parent == null) return new XElement("div", top.Nodes());

        // text that an advertisement or a wrapper split off
        double enough = Math.Max(10, scores.GetValueOrDefault(top) * 0.2);
        var siblings = top.Parent.Elements().ToList();
        var keep = new bool[siblings.Count];
        for (int i = siblings.Count - 1; i >= 0; i--)
        {
            var s = siblings[i];
            keep[i] = s == top
                || scores.GetValueOrDefault(s) >= enough
                || s.Name.LocalName is "p" or "ul" or "ol" or "dl" or "pre" or "blockquote" or "figure" or "table" && LinkDensity(s) < 0.25
                || i < siblings.IndexOf(top) && IsLead(s)
                || IsSideText(s)
                || IsHeading(s) && i + 1 < siblings.Count && keep[i + 1];
        }
        return new XElement("div", siblings.Where((_, i) => keep[i]));
    }

    /// <summary>The abstract of the article, often in its own box above the text.</summary>
    static bool IsLead(XElement e) =>
        e.Descendants("p").Any(p => TextOf(p).Length >= 100 && LinkDensity(p) < 0.25) && LinkDensity(e) < 0.4;

    // -------------------------------------------------------------- metadata
    static string? FindTitle(XElement page)
    {
        var title = Meta(page, "og:title") ?? NullIfEmpty(page.Descendants("title").Select(TextOf).FirstOrDefault());
        // "Article | Section | Site": the page heading is the clean title
        RemoveJunk(page, true); // hidden text in the heading
        var heading = page.Descendants("h1").Select(TextOf).FirstOrDefault(h => h.Length > 0 && (title == null || title.Contains(h, StringComparison.OrdinalIgnoreCase)));
        return heading ?? title;
    }

    static string? FindAuthor(XElement page, string html)
    {
        foreach (var name in new[] { "author", "article:author" })
            if (Meta(page, name) is { } a && !a.Contains('/') && !a.StartsWith('@')) return a; // not a profile address
        if (JsonAuthorRx().Match(html) is { Success: true } m)
        {
            try { return NullIfEmpty(JsonSerializer.Deserialize<string>(m.Groups[1].Value)); }
            catch (JsonException) { }
        }
        return page.Descendants().Where(e => Attr(e, "rel") == "author" || Attr(e, "itemprop") == "author")
            .Select(TextOf).FirstOrDefault(t => t.Length is > 0 and < 100);
    }

    static string? Meta(XElement page, string name) => page.Descendants("meta")
        .Where(m => (Attr(m, "property") + Attr(m, "name")).Equals(name, StringComparison.OrdinalIgnoreCase))
        .Select(m => NullIfEmpty(SpaceRx().Replace(Attr(m, "content"), " "))).FirstOrDefault(c => c != null);

    static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRx();

    [GeneratedRegex(@"display\s*:\s*none|visibility\s*:\s*hidden", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenRx();

    // whole words of a class or an id ("related-posts", "post_footer"), but not a state of the page ("has-sidebar").
    // "workshop-hint" is the course advertisement in the articles of angular.de and its sister sites.
    [GeneratedRegex(@"(?<![a-z])(?<!\b(?:has|with|without|no|is)-)(?:ads?|advert(?:s|isement|ising)?|sponsor(?:ed)?|promo|banner|breadcrumbs?|comments?|commentlist|disqus|cookies?|consent|gdpr|related|recommend(?:ed|ations)|newsletter|subscribe|paywall|pagination|pager|popup|modal|rss|share|sharing|sharedaddy|social|sidebar|menu|nav|navbar|navbox|footer|noprint|nocontent|editsection|outbrain|taboola|workshop-hint)(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex JunkNameRx();

    [GeneratedRegex(@"""author""\s*:\s*(?:\[\s*)?\{[^{}]*?""name""\s*:\s*(""(?:\\.|[^""\\])*"")")]
    private static partial Regex JsonAuthorRx();
}
