using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;

namespace Folio.Formats;

/// <summary>Documents without chapters of their own: TXT, Markdown, HTML, DOCX and DOC. They become HTML, cut at the headings.</summary>
public sealed partial class TextBook : HtmlEbook
{
    /// <summary>A chapter gets at least this much HTML, so that a short section does not start a new page.</summary>
    const int ChapterSize = 30_000;

    static readonly MarkdownPipeline Markdown = new MarkdownPipelineBuilder().UseAdvancedExtensions().UseYamlFrontMatter().Build();
    /// <summary>Obsidian shows each line break of a note. Other Markdown is often cut at a fixed width.</summary>
    static readonly MarkdownPipeline VaultMarkdown = new MarkdownPipelineBuilder().UseAdvancedExtensions().UseYamlFrontMatter().UseSoftlineBreakAsHardlineBreak().Build();

    readonly List<string> _chapters = new();
    readonly Func<string, byte[]?> _image;
    readonly string? _vault;

    /// <param name="path">The document.</param>
    /// <param name="converted">HTML or text that a converter made from it.</param>
    public TextBook(string path, byte[]? converted = null)
    {
        Path = System.IO.Path.GetFullPath(path);
        var data = converted ?? File.ReadAllBytes(Path);
        _image = LocalImage;
        string html;
        // Word opens files whatever their extension says, so there are .doc files with something else inside
        bool word = converted == null && HasExt(path, ".doc", ".docx");
        if (converted != null ? MarkupStart().IsMatch(Encoding.Latin1.GetString(data, 0, Math.Min(data.Length, 200))) : HasExt(path, ".html", ".htm"))
        {
            html = Ebooks.DecodeMarkup(data);
            Meta = WebArticle.ReadMeta(html);
            html = NotText().Replace(html, "");
        }
        else if (word && data.AsSpan().StartsWith("PK"u8))
        {
            var docx = new DocxReader(data);
            html = docx.Html;
            Meta = docx.Meta;
            _image = docx.Image;
        }
        else if (word && data.AsSpan().StartsWith(DocReader.Signature)) html = DocReader.ToHtml(data);
        else if (word && data.AsSpan().StartsWith("{\\rtf"u8)) throw new BookException("This is an RTF file. Save it as DOCX to read it.");
        else if (word) html = Ebooks.DecodeMarkup(data); // a web page saved as .doc
        else if (converted != null || HasExt(path, ".txt")) html = TextToHtml(DecodeText(data));
        else
        {
            _vault = VaultOf(Path);
            var md = Markdig.Markdown.ToHtml(FromObsidian(DecodeText(data), _vault != null), _vault != null ? VaultMarkdown : Markdown);
            html = Checkbox().Replace(CellEnd().Replace(md, "$0 | "), m => m.Value.Contains("checked") ? "☑" : "☐");
        }

        Split(html);
        if (converted == null && HasExt(path, ".md", ".markdown") && Heading().Match(html) is { Success: true } h && h.Groups[1].Value == "1")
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
        if (File.Exists(file)) return File.ReadAllBytes(file);
        // Obsidian finds a picture by its name, wherever it is in the vault
        var name = System.IO.Path.GetFileName(file);
        if (_vault == null || name.Length == 0 || name.AsSpan().ContainsAny('*', '?')) return null;
        var found = Directory.EnumerateFiles(_vault, name, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).FirstOrDefault();
        return found != null ? File.ReadAllBytes(found) : null;
    }

    // ------------------------------------------------------------- Obsidian
    static string? VaultOf(string path)
    {
        for (var dir = System.IO.Path.GetDirectoryName(path); dir != null; dir = System.IO.Path.GetDirectoryName(dir))
            if (Directory.Exists(System.IO.Path.Combine(dir, ".obsidian"))) return dir;
        return null;
    }

    /// <summary>Links, embedded files and callouts as usual Markdown. Comments and block names go only in a vault, where they are surely not text.</summary>
    public static string FromObsidian(string text, bool vault) => ObsidianSyntax().Replace(text.ReplaceLineEndings("\n"), m =>
    {
        if (m.Groups["code"].Success) return m.Value;
        if (m.Groups["hidden"].Success) return vault ? "" : m.Value;
        if (m.Groups["kind"] is { Success: true } kind)
        {
            var title = m.Groups["title"].Value.Trim();
            if (title.Length == 0) title = char.ToUpperInvariant(kind.Value[0]) + kind.Value[1..].ToLowerInvariant();
            var quote = m.Groups["quote"].Value.TrimEnd();
            return $"{quote} **{title.Replace("*", "")}**\n{quote}";
        }
        var target = m.Groups["target"].Value.Trim().TrimEnd('\\');
        if (m.Groups["embed"].Length > 0 && Picture().IsMatch(target)) return $"![](<{target}>)";
        var shown = m.Groups["alias"].Success ? m.Groups["alias"].Value : target.TrimStart('#').Replace("#^", "#").Replace("#", " > ");
        return SpecialChars().Replace(shown.Trim(), @"\$0");
    });

    [GeneratedRegex("""
        (?<code> ^[ \t>]*(?<fence>`{3,}|~{3,}) [\s\S]*? (^[ \t>]*\k<fence>[`~]*[ \t]*$ | \z) | (?<tick>`+)(?!`)[^\n]*?(?<!`)\k<tick>(?!`) | \$\$[\s\S]*?\$\$ )
        | (?<hidden> %%[\s\S]*?%% | (?<=\S)[ \t]+\^[A-Za-z0-9-]+[ \t]*$ )
        | ^(?<quote>[ \t]*>[ \t>]*)\[!(?<kind>[\w-]+)[^\]\n]*\][+-]?(?<title>[^\n]*)$
        | (?<embed>!?)\[\[(?<target>[^\[\]|\n]+)(\|(?<alias>[^\[\]\n]*))?\]\]
        """, RegexOptions.Multiline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ObsidianSyntax();
    [GeneratedRegex(@"\.(png|jpe?g|gif|bmp|webp|svg|avif)$", RegexOptions.IgnoreCase)]
    private static partial Regex Picture();
    [GeneratedRegex(@"[\\`*_\[\]<>~=$|]")]
    private static partial Regex SpecialChars();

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
    /// <summary>The first characters of a page, after a byte order mark (UTF-8, read as Latin-1).</summary>
    [GeneratedRegex(@"^(\u00EF\u00BB\u00BF)?\s*<[!?a-zA-Z]")]
    private static partial Regex MarkupStart();
    /// <summary>Scripts can contain headings. The end of the head is optional, so its tags go and its contents stay.</summary>
    [GeneratedRegex(@"<!--.*?-->|<(script|style|title)\b[^>]*(?<!/)>.*?</\1\s*>|</?head\b[^>]*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NotText();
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

    public static string TextToHtml(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Replace('\f', '\n').Replace('\u00A0', ' ').Replace("\u200B", "").Split('\n');
        for (int i = 0; i < lines.Length; i++) lines[i] = ExpandTabs(lines[i]).TrimEnd();
        var full = lines.Where(l => l.Length > 0).Select(l => l.Length).Order().ToList();
        if (full.Count == 0) return "";
        // three kinds of files: each line is a paragraph, lines cut at a fixed width, or short lines (notes, verse)
        bool lineIsParagraph = full.Where(n => n > 100).Sum() > full.Sum() / 2;
        bool wrapped = !lineIsParagraph && full[full.Count / 2] > 50;
        var keep = Aligned(lines);
        var goesOn = Broken(lines, keep, wrapped);
        HashSet<string>? words = null;

        var sb = new StringBuilder();
        string? open = null;
        void Close()
        {
            if (open != null) sb.Append($"</{open}>\n");
            open = null;
        }
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0)
            {
                int next = Array.FindIndex(lines, i, l => l.Length > 0);
                if (next < 0 || !goesOn[next]) Close();
                continue;
            }
            if (keep[i])
            {
                if (open != "pre") { Close(); sb.Append("<pre>"); open = "pre"; }
                else sb.Append('\n');
                sb.Append(WebUtility.HtmlEncode(line));
                continue;
            }
            if (open == "pre") Close();
            var trimmed = line.TrimStart();
            bool alone = (i == 0 || lines[i - 1].Length == 0) && (i == lines.Length - 1 || lines[i + 1].Length == 0);
            if (!goesOn[i] && trimmed.Length < 80 && (alone || lineIsParagraph) && ChapterLine().IsMatch(trimmed))
            {
                Close();
                sb.Append("<h2>").Append(WebUtility.HtmlEncode(trimmed)).Append("</h2>\n");
                continue;
            }
            // in cut text only the first line of a paragraph may be indented
            bool indented = trimmed.Length < line.Length && i > 0 && lines[i - 1].Length > 0 && !char.IsWhiteSpace(lines[i - 1][0]);
            if (!goesOn[i] && (lineIsParagraph || (wrapped && (indented || ListItem().IsMatch(trimmed))))) Close();
            if (open == null) sb.Append("<p>");
            else if (!goesOn[i] && !wrapped) sb.Append("<br/>\n");
            else if (sb.Length > 1 && sb[^1] is '-' or '\u00AD' && char.IsLetter(sb[^2]) && char.IsLower(trimmed[0]))
            {
                // "ca-" + "lm" is one word, "well-" + "known" keeps its hyphen
                words ??= Word().Matches(text).Select(m => m.Value.ToLowerInvariant()).ToHashSet();
                int from = sb.Length - 1;
                while (from > 0 && char.IsLetter(sb[from - 1])) from--;
                var whole = sb.ToString(from, sb.Length - 1 - from) + Word().Match(trimmed).Value;
                if (goesOn[i] || sb[^1] == '\u00AD' || words.Contains(whole.ToLowerInvariant())) sb.Length--;
            }
            else sb.Append('\n');
            open = "p";
            // short lines keep their columns
            if (!lineIsParagraph && !wrapped && !goesOn[i]) trimmed = trimmed.Replace("  ", "\u00A0\u00A0");
            sb.Append(WebUtility.HtmlEncode(trimmed));
        }
        Close();
        return sb.ToString();
    }

    static string ExpandTabs(string line)
    {
        for (int tab; (tab = line.IndexOf('\t')) >= 0;) line = line[..tab] + new string(' ', 8 - tab % 8) + line[(tab + 1)..];
        return line;
    }

    /// <summary>The runs of lines that are not empty.</summary>
    static IEnumerable<(int From, int To)> Blocks(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            int from = i;
            while (i < lines.Length && lines[i].Length > 0) i++;
            yield return (from, i);
        }
    }

    /// <summary>Lines whose spaces have a meaning: code, and tables, which have the same empty columns in each line.</summary>
    static bool[] Aligned(string[] lines)
    {
        var keep = new bool[lines.Length];
        foreach (var (from, to) in Blocks(lines))
        {
            if (to - from >= 3 && 2 * lines[from..to].Count(l => l[^1] is '{' or '}' or ';') >= to - from && lines[from..to].Any(l => l[^1] is '{' or '}'))
            {
                Array.Fill(keep, true, from, to - from);
                continue;
            }
            for (int i = from; i < to; i++)
            {
                int end = i, gaps = 0;
                for (int n; end < to && (n = Gaps(lines.AsSpan(i, end + 1 - i), end - i < 3 ? 2 : 1)) > 0; end++) gaps = n;
                // two lines can have one gap at the same place by accident
                if (end - i < 2 || (end - i == 2 && gaps < 2)) continue;
                Array.Fill(keep, true, i, end - i);
                i = end - 1;
            }
        }
        return keep;
    }

    /// <summary>How many strips of spaces go through all the lines, with text on both sides in most of them.</summary>
    static int Gaps(ReadOnlySpan<string> lines, int least)
    {
        int width = 0, count = 0, run = 0;
        foreach (var l in lines) width = Math.Max(width, l.Length);
        if (width > 250) return 0;
        for (int x = 0; x < width; x++)
        {
            bool empty = true;
            foreach (var l in lines) empty &= x >= l.Length || l[x] == ' ';
            if (empty) { run++; continue; }
            if (run >= least)
            {
                int both = 0;
                foreach (var l in lines) if (l.Length > x && l.AsSpan(0, x).ContainsAnyExcept(' ')) both++;
                if (both * 3 >= lines.Length * 2) count++;
            }
            run = 0;
        }
        return count;
    }

    /// <summary>Lines that go on with the sentence of the line before, in text that was broken at random places.</summary>
    static bool[] Broken(string[] lines, bool[] keep, bool wrapped)
    {
        var goesOn = new bool[lines.Length];
        bool Ends(string l) => ".!?:;…\"”»".Contains(l[^1]);
        bool Continues(string a, string b) => !Ends(a) && char.IsLower(b.TrimStart()[0]) && !ChapterLine().IsMatch(a.TrimStart());
        var blocks = Blocks(lines).Where(b => !keep[b.From] && !keep[b.To - 1]).ToList();
        foreach (var (from, to) in blocks)
        {
            if (wrapped || to - from < 3) continue;
            int lower = 0;
            bool prose = false; // verse has no sentence that starts in the middle of a line, and no split words
            for (int i = from; i < to; i++)
            {
                prose |= SentenceInside().IsMatch(lines[i]);
                if (i == from || !Continues(lines[i - 1], lines[i])) continue;
                lower++;
                prose |= lines[i - 1][^1] == '-';
            }
            if (!prose || 2 * lower < to - from - 1) continue;
            for (int i = from + 1; i < to; i++)
                goesOn[i] = !keep[i] && !keep[i - 1] && !ListItem().IsMatch(lines[i].TrimStart()) && !(Ends(lines[i - 1]) && lines[i][0] == ' ');
        }
        // an empty line in the middle of a sentence: only if the pieces give a complete sentence at the end
        for (int first = 0, last; first < blocks.Count; first = last + 1)
        {
            for (last = first; last + 1 < blocks.Count && Pieces(blocks[last], blocks[last + 1]); last++) { }
            var end = lines[blocks[last].To - 1];
            if (last == first || !Ends(end)) continue;
            if (last - first == 1 && lines[blocks[first].To - 1][^1] is not (',' or '-')) continue;
            for (int i = first + 1; i <= last; i++) goesOn[blocks[i].From] = true;
        }
        return goesOn;

        bool Pieces((int From, int To) a, (int From, int To) b)
        {
            string x = lines[a.To - 1], y = lines[b.From];
            return (a.To - a.From == 1 || b.To - b.From == 1) && Continues(x, y) && y[0] != ' ' && x.TrimStart().Contains(' ') && y.Contains(' ');
        }
    }

    [GeneratedRegex(@"^([-*•]|\d{1,3}[.)])\s+\S")]
    private static partial Regex ListItem();
    [GeneratedRegex(@"\p{Ll}[.!?]\s+\p{Lu}")]
    private static partial Regex SentenceInside();
    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Word();
    [GeneratedRegex(@"^(((chapter|part|book|kapitel|teil|глава|часть|книга|раздзел|частка|кніга)\s+([\dIVXLC]+|\p{L}+)\b)|(prologue|epilogue|prolog|epilog|vorwort|nachwort|пролог|эпилог|предисловие|послесловие|пралог|эпілог|прадмова)\.?$)", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterLine();
}
