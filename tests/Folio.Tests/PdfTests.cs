using Folio.Formats;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Folio.Tests;

public class PdfTests
{
    /// <summary>One page, made from words at positions. "gap" is added after each letter.</summary>
    static List<string> Lines(params (string text, double x, double y, double gap)[] words)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        foreach (var (text, x, y, gap) in words)
        {
            double at = x;
            foreach (var letter in text)
            {
                // a space only moves the position, like in a book from a typesetter
                if (letter == ' ') { at += 1.6; continue; }
                var drawn = page.AddText(letter.ToString(), 10, new PdfPoint(at, y), font)[0];
                at = drawn.EndBaseLine.X + gap;
            }
        }
        var path = Path.Combine(Path.GetTempPath(), $"folio-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, builder.Build());
        try
        {
            using var book = new PdfBook(path);
            return book.LoadChapter(0).Blocks.Select(b => b.Text).ToList();
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Tags_come_from_the_keywords()
    {
        var builder = new PdfDocumentBuilder();
        builder.AddPage(PageSize.A4);
        builder.DocumentInformation.Keywords = "one, two";
        var path = Path.Combine(Path.GetTempPath(), $"folio-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, builder.Build());
        try { Assert.Equal("one, two", Ebooks.ReadMetadata(path).Tags); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Chinese_text_uses_the_character_maps()
    {
        using var book = new PdfBook(Path.Combine(AppContext.BaseDirectory, "Samples", "chinese.pdf"));
        Assert.Equal("你好 Latin", Assert.Single(book.LoadChapter(0).Blocks).Text);
    }

    [Fact]
    public void Narrow_spaces_split_words_but_letter_spacing_does_not()
    {
        var lines = Lines(("Die wichtigsten Logogramme des Deutschen", 50, 700, 0), ("Sperrsatz", 50, 600, 1.6));
        Assert.Equal("Die wichtigsten Logogramme des Deutschen Sperrsatz", string.Join(" ", lines));
    }

    [Theory]
    [InlineData(20, "laden | lud, ludest | lade | geladen (hat)")] // the next row is further away than the second line
    [InlineData(12, "laden | lud, | lade | geladen")]              // equal distances: it can be a row with empty cells
    public void Second_line_of_a_cell_joins_its_row(double nextRow, string expected)
    {
        var lines = Lines(
            ("laden", 50, 700, 0), ("lud,", 150, 700, 0), ("lade", 250, 700, 0), ("geladen", 350, 700, 0),
            ("ludest", 150, 688, 0), ("(hat)", 350, 688, 0),
            ("lesen", 50, 688 - nextRow, 0), ("las", 150, 688 - nextRow, 0), ("lese", 250, 688 - nextRow, 0), ("gelesen", 350, 688 - nextRow, 0));
        Assert.Contains(expected, lines);
        Assert.Contains("lesen | las | lese | gelesen", lines);
    }
}
