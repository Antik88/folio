using Folio.Text;

namespace Folio.Tests;

public class CodeTests
{
    static Block Pre(string html) => Assert.Single(HtmlToDocument.Parse(html).Blocks, b => b.Kind == BlockKind.Pre);

    [Theory]
    [InlineData("<pre>if x:\n\ty = 1\n\nend</pre>", "if x:\n    y = 1\n\nend")]
    [InlineData("<pre><code>a;<br>b;<br><br>c;</code></pre>", "a;\nb;\n\nc;")]
    [InlineData("<pre><div>a;</div><div>  b;</div></pre>", "a;\n  b;")]
    [InlineData("<pre><span>a;</span>\n<span></span>\n<span>b;</span></pre>", "a;\n\nb;")]
    public void Code_keeps_its_lines_and_indentation(string html, string expected) => Assert.Equal(expected, Pre(html).Text);

    static string Marked(string code, TextStyle style)
    {
        var styles = CodeStyles.Add(code, null) ?? new TextStyle[code.Length];
        return string.Concat(code.Select((c, i) => (styles[i] & style) != 0 ? c : ' ')).Trim();
    }

    [Fact]
    public void Comments_strings_and_keywords_are_marked()
    {
        const string code = "return get('http://a.b/c'); // it's for you";
        Assert.Equal("return", Marked(code, TextStyle.Keyword));
        Assert.Equal("'http://a.b/c'", Marked(code, TextStyle.String));
        Assert.Equal("// it's for you", Marked(code, TextStyle.Comment));
        Assert.Equal("`a\nb`", Marked("x = `a\nb`;", TextStyle.String));
        Assert.Equal("", Marked("#include <a.h>;", TextStyle.Comment));
        Assert.Null(CodeStyles.Add("Two roads diverged\nin a wood, and I", null)); // a poem
    }

    [Fact]
    public void Inline_code_is_marked_in_the_text()
    {
        var b = HtmlToDocument.Parse("<p>call <code>set()</code> now</p>").Blocks[0];
        Assert.Equal("set()", string.Concat(b.Text.Where((_, i) => b.Styles![i].HasFlag(TextStyle.Code))));
        var line = Assert.Single(Layout.Build(HtmlToDocument.Parse("<pre>a = 1;</pre>"), 40).Lines, l => l.Code && l.Text.Length > 0);
        Assert.Equal("   a = 1;", line.Text);
    }
}
