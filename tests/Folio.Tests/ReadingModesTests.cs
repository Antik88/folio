using Folio.Data;
using Folio.Reading;
using Folio.Text;

namespace Folio.Tests;

public class ReadingModesTests
{
    static string Bold(string text, bool wordGoesOn = false, TextStyle[]? styles = null)
    {
        var bold = ReadingModes.BoldStarts(new Line(text, styles, LineKind.Text), wordGoesOn)!;
        return string.Concat(text.Select((c, i) => bold[i] || c == ' ' ? c : '.'));
    }

    [Theory]
    [InlineData("reading is easier", "rea.... i. eas...")]
    [InlineData("  - a don't, 1984!", "  . a do.... 19...")]
    [InlineData("Чапаев и ўсё", "Чап... и ўс.")]
    [InlineData("e\u0301te\u0301", "e\u0301t..")] // a letter and its mark stay together
    [InlineData("你好世界 ok ไทย 😀", ".... o. ... ..")]
    [InlineData("", "")]
    public void Bold_word_starts(string text, string bold) => Assert.Equal(bold, Bold(text));

    [Fact]
    public void Bold_starts_skip_split_words_code_and_headings()
    {
        Assert.Equal("..... wo...", Bold("chiff words", wordGoesOn: true));
        Assert.Equal(".... wo..", Bold("code word", styles: [.. Enumerable.Repeat(TextStyle.Code, 4), .. new TextStyle[5]]));
        Assert.Null(ReadingModes.BoldStarts(new Line("Title", null, LineKind.Heading)));
        Assert.Null(ReadingModes.BoldStarts(new Line("x = 1", null, LineKind.Text) { Code = true }));
    }

    static List<Line> Lines(string html, bool gap = true) => Layout.Build(HtmlToDocument.Parse(html), 20, set: new ReaderSettings { ParagraphGap = gap }).Lines;
    static string Long(int lines) => string.Join(' ', Enumerable.Repeat("abcdefghijklmnop", lines)); // one word on each line

    /// <summary>Press the key until the end; returns (top, focus) after each step.</summary>
    static List<(int Top, int Focus)> Walk(List<Line> lines, int top, int focus, int page, bool down)
    {
        var steps = new List<(int, int)>();
        while (ReadingModes.Move(lines, top, focus, page, down) is { } next)
        {
            steps.Add(next);
            (top, focus) = next;
            Assert.InRange(focus, top, top + page - 1); // always visible
            Assert.True(steps.Count < 100);
        }
        return steps;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Focus_visits_each_paragraph_down_and_up(bool gap)
    {
        var lines = Lines("<h1>T</h1><p>one</p><p>" + Long(3) + "</p><p>two</p><hr/><p>three</p><p>" + Long(9) + "</p><p>end</p>", gap);
        string Name(int row) => lines[row].Text.Trim();
        var all = new[] { "one", "abcdefghijklmnop", "two", "three", "abcdefghijklmnop", "end" };
        static IEnumerable<string> Once(IEnumerable<string> names) => names.Where((n, i) => i == 0 || n != names.ElementAt(i - 1));

        int first = ReadingModes.FirstFocus(lines, 0, 5);
        Assert.Equal("T", Name(first));
        var down = Walk(lines, 0, first, 5, down: true);
        Assert.Equal(all, Once(down.Select(s => Name(s.Focus))));
        var up = Walk(lines, down[^1].Top, down[^1].Focus, 5, down: false);
        Assert.Equal(all.Reverse().Skip(1).Append("T"), Once(up.Select(s => Name(s.Focus))));
        Assert.Equal(0, up[^1].Top);
    }

    [Fact]
    public void Focus_shows_every_line_of_a_long_paragraph()
    {
        var lines = Lines("<p>one</p><p>" + Long(12) + "</p><p>end</p>");
        foreach (var down in new[] { true, false })
        {
            int top = down ? 0 : lines.Count - 5;
            var seen = Walk(lines, top, down ? 0 : lines.FindIndex(l => l.Text == "end"), 5, down).SelectMany(s => Enumerable.Range(s.Top, 5)).ToHashSet();
            Assert.All(Enumerable.Range(2, 12), row => Assert.Contains(row, seen));
        }
    }

    [Fact]
    public void Lines_of_a_verse_are_one_paragraph()
    {
        var lines = Lines("<p>first<br/>second</p><p>third</p>");
        Assert.True(ReadingModes.SameParagraph(lines[0], lines[1]));
        Assert.False(ReadingModes.SameParagraph(lines[0], lines.First(l => l.Text == "third")));
    }

    [Fact]
    public void Dimmed_text_is_between_the_colours_of_the_theme()
    {
        Assert.Equal(8, ReadingModes.Dim(-1, 0));
        Assert.Equal(Tui.Style.Rgb(80, 80, 80), ReadingModes.Dim(Tui.Style.Rgb(200, 200, 200), Tui.Style.Rgb(0, 0, 0)));
    }
}
