using System.Text.RegularExpressions;
using Folio.Formats;
using Markdig;

namespace Folio;

sealed class AddOn : IAddOn
{
    public IEbook Open(string path, byte[]? converted) => MarkdownFile.Open(path);
    public BookMeta? ReadMeta(string path) => MarkdownFile.Open(path).Meta;
}

/// <summary>Markdown, also with the syntax of Obsidian.</summary>
public static class MarkdownFile
{
    static readonly MarkdownPipeline Markdown = new MarkdownPipelineBuilder().UseAdvancedExtensions().UseYamlFrontMatter().Build();
    /// <summary>Obsidian shows each line break of a note. Other Markdown is often cut at a fixed width.</summary>
    static readonly MarkdownPipeline VaultMarkdown = new MarkdownPipelineBuilder().UseAdvancedExtensions().UseYamlFrontMatter().UseSoftlineBreakAsHardlineBreak().Build();

    public static TextBook Open(string path)
    {
        path = Path.GetFullPath(path);
        var vault = VaultOf(path);
        var text = TextBook.DecodeText(File.ReadAllBytes(path));
        var md = Markdig.Markdown.ToHtml(FromObsidian(text, vault != null), vault != null ? VaultMarkdown : Markdown);
        var html = Checkbox.Replace(CellEnd.Replace(md, "$0 | "), m => m.Value.Contains("checked") ? "☑" : "☐");
        return new TextBook(path, html, new BookMeta(Title: TextBook.Title(html), Tags: TagsOf(text, vault != null)), src => TextBook.LocalImage(path, src) ?? VaultImage(vault, src));
    }

    /// <summary>The list at the start of the file. In a vault also each #tag, elsewhere this can be text or code.</summary>
    public static List<string> TagsOf(string text, bool vault)
    {
        text = text.ReplaceLineEndings("\n");
        var start = FrontMatter.Match(text);
        var tags = TagList.Match(start.Value).Groups["list"].Value.Split([',', '[', ']', '\n'])
            .Select(t => t.Trim().TrimStart('-').Trim(' ', '"', '\'')).ToList();
        if (vault) tags.AddRange(HashTag.Matches(ObsidianSyntax.Replace(text[start.Length..], " ")).Select(m => m.Value));
        return tags;
    }

    static readonly Regex FrontMatter = new(@"\A---[ \t]*\n([\s\S]*?\n)?---[ \t]*(\n|\z)");
    static readonly Regex TagList = new(@"^tags?:(?<list>[^\n]*(\n[ \t]*-[ \t][^\n]*)*)", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex HashTag = new(@"(?<!\S)#[\w/-]*[\p{L}_/-][\w/-]*"); // a number alone is not a tag

    /// <summary>Obsidian finds a picture by its name, wherever it is in the vault.</summary>
    static byte[]? VaultImage(string? vault, string src)
    {
        if (vault == null || Path.IsPathRooted(src) || src.Contains(':')) return null;
        var name = Path.GetFileName(src.Split('?', '#')[0]);
        if (name.Length == 0 || name.AsSpan().ContainsAny('*', '?')) return null;
        var found = Directory.EnumerateFiles(vault, name, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).FirstOrDefault();
        return found != null ? File.ReadAllBytes(found) : null;
    }

    static string? VaultOf(string path)
    {
        for (var dir = Path.GetDirectoryName(path); dir != null; dir = Path.GetDirectoryName(dir))
            if (Directory.Exists(Path.Combine(dir, ".obsidian"))) return dir;
        return null;
    }

    /// <summary>Links, embedded files and callouts as usual Markdown. Comments and block names go only in a vault, where they are surely not text.</summary>
    public static string FromObsidian(string text, bool vault) => ObsidianSyntax.Replace(text.ReplaceLineEndings("\n"), m =>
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
        if (m.Groups["embed"].Length > 0 && Picture.IsMatch(target)) return $"![](<{target}>)";
        var shown = m.Groups["alias"].Success ? m.Groups["alias"].Value : target.TrimStart('#').Replace("#^", "#").Replace("#", " > ");
        return SpecialChars.Replace(shown.Trim(), @"\$0");
    });

    static readonly Regex ObsidianSyntax = new("""
        (?<code> ^[ \t>]*(?<fence>`{3,}|~{3,}) [\s\S]*? (^[ \t>]*\k<fence>[`~]*[ \t]*$ | \z) | (?<tick>`+)(?!`)[^\n]*?(?<!`)\k<tick>(?!`) | \$\$[\s\S]*?\$\$ )
        | (?<hidden> %%[\s\S]*?%% | (?<=\S)[ \t]+\^[A-Za-z0-9-]+[ \t]*$ )
        | ^(?<quote>[ \t]*>[ \t>]*)\[!(?<kind>[\w-]+)[^\]\n]*\][+-]?(?<title>[^\n]*)$
        | (?<embed>!?)\[\[(?<target>[^\[\]|\n]+)(\|(?<alias>[^\[\]\n]*))?\]\]
        """, RegexOptions.Multiline | RegexOptions.IgnorePatternWhitespace);
    static readonly Regex Picture = new(@"\.(png|jpe?g|gif|bmp|webp|svg|avif)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex SpecialChars = new(@"[\\`*_\[\]<>~=$|]");
    static readonly Regex CellEnd = new(@"</t[dh]>(?=\s*<t[dh])");
    static readonly Regex Checkbox = new(@"<input\b[^>]*type=""checkbox""[^>]*>");
}
