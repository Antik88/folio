using Folio.Text;
using Folio.Tui;

namespace Folio.Tests;

public class TextTests
{
    static List<Line> Lay(string html, int width = 40) => Layout.Build(HtmlToDocument.Parse(html), width).Lines;

    static List<string> Texts(string html, int width = 40) => Lay(html, width).Select(l => l.Text).ToList();

    [Fact]
    public void Paragraphs_are_separated_by_one_blank_line_and_end_with_stars()
    {
        var t = Texts("<html><head><title>x</title><style>p{}</style></head><body><p>One</p><div><p>Two</p></div></body></html>");
        Assert.Equal(["One", "", "Two", "", TextWidth.Center("***", 40)], t);
    }

    [Fact]
    public void Br_breaks_the_line_without_a_gap()
    {
        var t = Texts("<p>line one<br/>line two</p><p>next</p>");
        Assert.Equal(["line one", "line two", "", "next"], t.Take(4));
    }

    [Fact]
    public void Lines_never_exceed_the_width_and_keep_all_words()
    {
        var text = string.Join(' ', Enumerable.Range(0, 200).Select(i => i % 7 == 0 ? "антидисэстаблишментарианство" : "слово" + i));
        var lines = Texts($"<p>{text}</p>", 23);
        Assert.All(lines, l => Assert.True(TextWidth.Of(l) <= 23, l));
        var joined = string.Join("", lines.Where(l => l.Trim() != "***")).Replace(" ", "");
        Assert.Equal(text.Replace(" ", ""), joined);
    }

    [Fact]
    public void Wide_characters_count_double()
    {
        var lines = Texts("<p>漢字漢字漢字漢字漢字漢字</p>", 10);
        Assert.Equal("漢字漢字漢", lines[0]);
        Assert.Equal("字漢字漢字", lines[1]);
    }

    [Fact]
    public void Hyphenated_words_break_after_the_hyphen()
    {
        var lines = Texts("<p>aaaa bbbbbbb-cccccc</p>", 14);
        Assert.Equal("aaaa bbbbbbb-", lines[0]);
        Assert.Equal("cccccc", lines[1]);
    }

    [Fact]
    public void Styles_follow_their_words_across_wrapping()
    {
        var lines = Lay("<p>plain plain <i>italic words here</i> <b>bold</b></p>", 16);
        string all = "";
        foreach (var l in lines.Where(l => l.Kind == LineKind.Text))
            for (int i = 0; i < l.Text.Length; i++)
            {
                var st = l.StyleAt(i);
                if (l.Text[i] == ' ') continue;
                all += (st & TextStyle.Italic) != 0 ? 'I' : (st & TextStyle.Bold) != 0 ? 'B' : 'p';
            }
        Assert.Equal("pppppppppp" + "IIIIIIIIIIIIIII" + "BBBB", all);
    }

    [Fact]
    public void Headings_are_centred_and_bold()
    {
        var l = Lay("<h2>Title</h2><p>x</p>", 20)[0];
        Assert.Equal(LineKind.Heading, l.Kind);
        Assert.Equal("       Title", l.Text);
        Assert.True((l.StyleAt(8) & TextStyle.Bold) != 0);
    }

    [Fact]
    public void Lists_quotes_and_images()
    {
        var t = Texts("<ul><li>first item that wraps around</li></ul><blockquote>quoted</blockquote><img src=\"a%20b.png\"/>", 20);
        Assert.Equal(" - first item that", t[0]);
        Assert.Equal("   wraps around", t[1]);
        Assert.Contains("   quoted", t);
        var img = Lay("<p>x</p><img src=\"a%20b.png\"/>", 20).First(l => l.Kind == LineKind.Image);
        Assert.Equal("a b.png", img.ImageSrc);
        Assert.Contains("[IMAGE]", img.Text);
    }

    [Fact]
    public void Superscripts_and_entities()
    {
        var t = Texts("<p>E=mc<sup>2</sup> H<sub>2</sub>O x<sup>note</sup> &laquo;a&nbsp;b&raquo; &amp;</p>", 60);
        Assert.Equal("E=mc² H₂O x^{note} «a\u00A0b» &", t[0]);
    }

    [Fact]
    public void Anchors_point_at_their_rows()
    {
        var lay = Layout.Build(HtmlToDocument.Parse("<p>a</p><p>b</p><h1 id=\"ch2\">Two</h1><p>c</p><a name=\"end\"></a>"), 30);
        Assert.Equal("Two", lay.Lines[lay.Anchors["ch2"]].Text.Trim());
        Assert.True(lay.Anchors.ContainsKey("end"));
    }

    [Fact]
    public void Broken_markup_does_not_throw()
    {
        var t = Texts("<p>unclosed <b>bold <i>and < 3 > 2 <p>next <!-- comment --> &bogus; <br text");
        Assert.Contains(t, l => l.Contains("unclosed"));
        Assert.Contains(t, l => l.Contains("< 3 > 2"));
    }

    [Fact]
    public void Letters_ignore_whitespace_and_placeholders()
    {
        var doc = HtmlToDocument.Parse("<p>ab c</p><img src=x.png/><p>d</p>");
        Assert.Equal(4, doc.Letters);
        Assert.Equal(4, Layout.Build(doc, 20).Lines.Sum(l => l.Letters));
    }

    [Theory]
    [InlineData("hello", 10, true, "hello     ")]
    [InlineData("hello world", 8, false, "hello w…")]
    [InlineData("漢字漢字", 5, false, "漢字…")]
    public void Fit(string s, int w, bool pad, string expected) => Assert.Equal(expected, TextWidth.Fit(s, w, pad));

    [Theory]
    [InlineData('о', ConsoleKey.J, false, "j")]
    [InlineData('л', ConsoleKey.K, false, "k")]
    [InlineData('Р', ConsoleKey.H, true, "H")]
    [InlineData('.', ConsoleKey.OemPeriod, false, ".")]
    [InlineData('ж', ConsoleKey.Oem1, false, ";")]
    [InlineData('/', ConsoleKey.Oem2, false, "/")]
    [InlineData('\x04', ConsoleKey.D, false, "<C-d>")]
    public void Keys_follow_the_physical_layout(char ch, ConsoleKey key, bool shift, string name)
    {
        bool ctrl = ch < ' ';
        var k = Terminal.Translate(new ConsoleKeyInfo(ch, key, shift, false, ctrl));
        Assert.Equal(name, k.Name);
    }
}
