using Folio.Formats;
using Xunit;

namespace Folio.Tests;

public sealed class TextBookTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("folio-text").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void JoinsSentencesThatWereBrokenAtRandomPlaces()
    {
        var html = PlainText.ToHtml("The    keeper  climbed\tthe stairs before   \r\n   sunset. The lamp was   clean,  the oil\r\nwas full, and the sea was ca-\r\nlm.   He wrote the time\r\n\r\nThe first waves\r\n\r\nreached the rocks,\r\n\r\nand the old door\r\n\r\nbegan to move.\r\n");
        Assert.Equal(2, html.Split("<p>").Length - 1);
        Assert.Contains("sea was calm.", html);
        Assert.Contains("The first waves\nreached the rocks,\nand the old door\nbegan to move.", html);
    }

    [Theory]
    [InlineData("Shall I compare thee\nto a summer's day\nthou art more lovely\nand more temperate")] // verse
    [InlineData("milk\n\nblack bread\n\ngreen tea\n\ncheese")]                                         // notes
    [InlineData("- one thing\n- two things\n- three things")]
    public void KeepsShortLinesApart(string text)
    {
        var html = PlainText.ToHtml(text);
        Assert.Equal(text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, html.Split("<p>").Length - 1 + html.Split("<br/>").Length - 1);
    }

    [Fact]
    public void KeepsColumnsAndCode()
    {
        var table = "                x         y\nMean      17.9033  548.0100\nMode           NA        NA\nStdError   0.3301    4.5807\nSum      107.4200 3288.0600";
        var code = "if (x)   {\n    return 1;\n}";
        // one very long line must not change the others
        var html = PlainText.ToHtml("== Task ==\n" + table + "\n\n" + code + "\n\n" + string.Concat(Enumerable.Repeat("A long line. ", 60)));
        Assert.Contains("<pre>" + table + "</pre>", html);
        Assert.Contains("<pre>" + code + "</pre>", html);
    }

    [Fact]
    public void HyphenAtTheEndOfACutLine()
    {
        var tail = " and then some more words that fill the line to its end";
        var html = PlainText.ToHtml($"It was a well-\nknown lighthouse{tail}\nA lighthouse stood there{tail} light-\nhouse{tail}\n{tail.Trim()}{tail}");
        Assert.Contains("well-known", html);
        Assert.DoesNotContain("light-", html);
    }

    [Theory]
    [InlineData("---\ntitle: x\ntags: [one, \"two words\"]\n---\ntext", "one, two words")]
    [InlineData("---\r\ntags:\r\n  - one\r\n  - a/b\r\ndate: 1\r\n---\r\n", "one, a/b")]
    [InlineData("tags: no\n\ntext #tag", "tag")]
    [InlineData("# Title\nStatus: #finished #42 a#b [[Note#Part]] `#code`\n```\n#include\n```\n#дом", "finished, дом")]
    public void TagsOfAMarkdownFile(string text, string tags)
    {
        Assert.Equal(tags, Folio.Data.Tags.FromFile(MarkdownFile.TagsOf(text, true)));
        if (!text.StartsWith("---")) Assert.Empty(Folio.Data.Tags.FromFile(MarkdownFile.TagsOf(text, false)));
    }

    [Fact]
    public void ReadsObsidianSyntax()
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".obsidian"));
        Directory.CreateDirectory(Path.Combine(_dir, "files"));
        Directory.CreateDirectory(Path.Combine(_dir, "notes"));
        File.WriteAllBytes(Path.Combine(_dir, "files", "my pic.png"), [1, 2, 3]);
        var note = Path.Combine(_dir, "notes", "n.md");
        File.WriteAllText(note, "one\ntwo %%secret%% ^id\n\n>[!Info]\n> body\n\n> [!warning]- My title\n> text\n\n[[Note|alias]] [[A_b#Part]] ![[my pic.png|300]]\n\n| a | b |\n|---|---|\n| [[X\\|y]] | z |\n\n`[[code]]`\n\n```\n[[block]] %%x%%\n```\n");
        using var book = MarkdownFile.Open(note);
        var html = MarkdownFile.FromObsidian(File.ReadAllText(note), true);
        Assert.Contains("> **Info**\n>", html);
        Assert.Contains("> **My title**\n>", html);
        Assert.Contains("alias A\\_b \\> Part ![](<my pic.png>)", html);
        Assert.Contains("| y | z |", html);
        Assert.Contains("`[[code]]`", html);
        Assert.Contains("[[block]] %%x%%", html);
        Assert.DoesNotContain("secret", html);
        Assert.DoesNotContain("^id", html);
        Assert.Contains("secret", MarkdownFile.FromObsidian("%%secret%%", false));
        Assert.Equal([1, 2, 3], book.GetImage(0, "my pic.png")!.Value.Data);
    }
}
