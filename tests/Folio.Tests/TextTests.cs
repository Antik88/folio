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

    [Fact]
    public void Ordered_lists_have_numbers()
    {
        var t = Texts("<ol><li>one<ul><li>in</li></ul></li><li><p>two</p><p>more</p></li></ol><ol start=\"9\"><li>nine</li><li>ten is long enough so that this line has to wrap</li></ol>", 40);
        Assert.Contains(" 1. one", t);
        Assert.Contains("    - in", t);
        Assert.Contains(" 2. two", t);
        Assert.Contains("    more", t);
        Assert.Contains(" 9. nine", t);
        Assert.Contains(" 10. ten is long enough so that this", t);
        Assert.Contains("     line has to wrap", t);
    }

    [Fact]
    public void Contents_lists_have_no_numbers()
    {
        var t = Texts("<nav><ol><li>Chapter 1</li></ol></nav><ol><li>one</li></ol>", 40);
        Assert.Contains(" - Chapter 1", t);
        Assert.Contains(" 1. one", t);
    }

    [Fact]
    public void List_markers_are_in_plain_text_but_not_in_progress()
    {
        var doc = HtmlToDocument.Parse("<ol><li>ab<ul><li>cd</li></ul></li></ol>");
        Assert.Equal(" 1. ab\n\n    - cd\n\n", doc.PlainText());
        Assert.Equal(4, doc.Letters);
        Assert.Equal(4, Layout.Build(doc, 40).Lines.Sum(l => l.Letters));
    }

    [Fact]
    public void Scene_breaks_and_inline_quotes()
    {
        var doc = HtmlToDocument.Parse("<p>He said <q>come <q>in</q></q>.</p><hr/><p>x</p>");
        var t = Layout.Build(doc, 40).Lines.Select(l => l.Text.Trim()).ToList();
        Assert.Contains("He said “come ‘in’”.", t);
        Assert.Contains(Layout.RuleText, t);
        Assert.Contains(Layout.RuleText, doc.PlainText());
    }

    [Fact]
    public void Letters_in_two_parts_are_joined()
    {
        // Belarusian ў ё й and German ü ö, as macOS and some converters store them
        var t = Texts("<p>у\u0306се у\u0306 нашай кай\u0308 Mu\u0308ller scho\u0308n зе&#1080;&#774;</p>", 60);
        Assert.Equal("\u045Eсе \u045E нашай кай\u0308 M\u00FCller sch\u00F6n зе\u0439", t[0]);
    }

    [Theory]
    [InlineData("сель\u00ADска\u00ADгаспадарчы", 10, "сельска-", "гаспадарчы")]
    [InlineData("Donau\u00ADdampf\u00ADschiff", 12, "Donaudampf-", "schiff")]
    public void Soft_hyphens_show_only_where_a_word_is_split(string word, int width, string first, string second)
    {
        static string Seen(string s) => s.Replace("\u00AD", "");
        Assert.Equal(Seen(word), Texts($"<p>{word}</p>", 60)[0]);
        var t = Texts($"<p>{word}</p>", width);
        Assert.Equal([first, second], t.Take(2).Select(Seen));
        Assert.All(t, l => Assert.True(TextWidth.Of(l) <= width));
        Assert.Equal(Seen(word), HtmlToDocument.Parse($"<p>{word}</p>").PlainText().Trim());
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
    [InlineData('ў', ConsoleKey.O, false, "o")]
    [InlineData('і', ConsoleKey.B, false, "b")]
    [InlineData('.', ConsoleKey.Oem2, false, "/")]
    [InlineData(',', ConsoleKey.Oem2, true, "?")]
    public void Keys_follow_the_physical_layout(char ch, ConsoleKey key, bool shift, string name)
    {
        bool ctrl = ch < ' ';
        var k = Terminal.Translate(new ConsoleKeyInfo(ch, key, shift, false, ctrl));
        Assert.Equal(name, k.Name);
        Assert.Equal(ch, k.Char); // what a text prompt gets
    }

    [Fact]
    public void AltGr_types_a_character() =>
        Assert.Equal("@", Terminal.Translate(new ConsoleKeyInfo('@', ConsoleKey.Q, false, alt: true, control: true)).Name);

    [Theory]
    [InlineData("<ol><li>a<ul><li>b<li>c</ul><li>d</ol><p>end</p>")]
    [InlineData("<ol><li>a<ul><li>b</li><li>c</li></ul></li><li>d</li></ol><p>end</p>")]
    public void List_items_may_omit_their_end_tag(string html) =>
        Assert.Equal([" 1. a", "    - b", "    - c", " 2. d", "end"],
            Layout.Build(HtmlToDocument.Parse(html), 40).Lines.Select(l => l.Text).Where(l => l.Length > 0).SkipLast(1));

    [Fact]
    public void Reader_settings_change_the_layout()
    {
        var doc = HtmlToDocument.Parse("<h1>Title</h1><p>First.</p><p>Second.</p><ul><li>item</li></ul>");
        var set = new Folio.Data.ReaderSettings { ParagraphGap = false, ParagraphIndent = 3, HeadingAlign = Folio.Data.HeadingAlign.Left, ChapterEnd = "~" };
        var book = Layout.Build(doc, 21, set: set);
        Assert.Equal(["Title", "", "   First.", "   Second.", "", " - item", "", "          ~          "], book.Lines.Select(l => l.Text));
        Assert.Equal(Layout.Build(doc, 21).Lines.Sum(l => l.Letters), book.Lines.Sum(l => l.Letters)); // the progress stays the same
        set.ChapterEnd = "";
        Assert.Equal("", Layout.Build(doc, 21, set: set).Lines[^1].Text.Trim());
    }

    [Fact]
    public void A_code_block_is_a_panel_with_padding_that_is_not_text()
    {
        const string html = "<p>a</p><pre><code>if (x)\n\n  0123456789abcdef</code></pre><p>b</p>";
        var panel = Lay(html, 20).SkipWhile(l => !l.Code).TakeWhile(l => l.Code).ToList();
        Assert.Equal(["", "   if (x)", "   ", "     0123456789ab", "   cdef", ""], panel.Select(l => l.Text));
        Assert.Equal([false, false, false, false, true, false], panel.Select(l => l.Continues));
        Assert.All(panel, l => Assert.True(TextWidth.Of(l.Text) <= 20 - Layout.CodePad));
        Assert.Equal(["a", "", "", "b"], Lay(html, 20).Where(l => !l.Code).Select(l => l.Text).Take(4));

        var doc = HtmlToDocument.Parse(html);
        Assert.Equal(doc.Letters, Layout.Build(doc, 20).Lines.Sum(l => l.Letters));
        Assert.All([panel[0], panel[^1]], l => Assert.Equal(LineKind.Decoration, l.Kind)); // read-aloud skips these
    }

    [Theory]
    [InlineData("<pre>one<br/>two<br/><br/>three</pre>", new[] { "", "   one", "   two", "   ", "   three", "" })]
    [InlineData("<pre><div>one</div><div>two</div></pre>", new[] { "", "   one", "   two", "" })]
    public void Tags_for_the_lines_of_a_code_block_do_not_split_it(string html, string[] expected) =>
        Assert.Equal(expected, Lay(html).TakeWhile(l => l.Code).Select(l => l.Text));

    [Theory]
    [InlineData("code")]
    [InlineData("kbd")]
    [InlineData("samp")]
    [InlineData("tt")]
    public void Inline_code_has_a_style_and_no_extra_spaces(string tag)
    {
        var l = Lay($"<p>the <b><{tag}>signal</{tag}></b> function</p>")[0];
        Assert.Equal("the signal function", l.Text);
        Assert.False(l.Code);
        Assert.Equal("signal", string.Concat(l.Text.Where((_, i) => l.StyleAt(i) == (TextStyle.Bold | TextStyle.Code))));
        Assert.Equal(6, l.Styles!.Count(s => (s & TextStyle.Code) != 0));
    }
}
