using System.IO.Compression;
using System.Text;
using Folio.Formats;
using Folio.Text;

namespace Folio.Tests;

/// <summary>TXT, Markdown, Word and PDF. The sample.* files are one text, saved by LibreOffice in three formats.</summary>
public sealed class DocumentTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("folio-documents-").FullName;
    public DocumentTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    public void Dispose() => Directory.Delete(_dir, true);

    string Write(string name, byte[] data)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    static List<Block> Blocks(IEbook book) => Enumerable.Range(0, book.ChapterCount).SelectMany(i => book.LoadChapter(i).Blocks).ToList();
    List<Block> Txt(string text)
    {
        using var book = Ebooks.Open(Write("t.txt", Encoding.UTF8.GetBytes(text)));
        return Blocks(book);
    }

    [Fact]
    public void Tags_come_from_the_keywords()
    {
        var docx = Write("t.docx", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "sample.docx")));
        using (var zip = ZipFile.Open(docx, ZipArchiveMode.Update))
        {
            zip.GetEntry("docProps/core.xml")!.Delete();
            using var w = new StreamWriter(zip.CreateEntry("docProps/core.xml").Open());
            w.Write("""<cp:coreProperties xmlns:cp="c"><cp:category>Manual</cp:category><cp:keywords>one; two</cp:keywords></cp:coreProperties>""");
        }
        Assert.Equal("Manual, one, two", Ebooks.ReadMetadata(docx).Tags);

        // two records: a header of 136 bytes with the EXTH list (two subjects), and the text
        const int head = 78 + 2 * 8;
        var mobi = new byte[head + 136];
        void Number(int at, int value) => System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(mobi.AsSpan(at), value);
        "BOOKMOBI"u8.CopyTo(mobi.AsSpan(60));
        mobi[77] = 2;
        Number(78, head);
        mobi[head + 1] = 1; // no compression
        mobi[head + 9] = 1; // one text record
        "MOBI"u8.CopyTo(mobi.AsSpan(head + 16));
        Number(head + 20, 120);
        Number(head + 28, 65001);
        Number(head + 0x80, 0x40);
        byte[] list = [.. "EXTH"u8, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 105, 0, 0, 0, 11, .. "one"u8, 0, 0, 0, 105, 0, 0, 0, 11, .. "two"u8];
        Number(86, mobi.Length + list.Length);
        Number(head + 4, 8);
        Assert.Equal("one, two", Folio.Data.Tags.FromFile(Ebooks.Open(Write("t.mobi", [.. mobi, .. list, .. "<p>x</p>"u8])).Meta.Tags));
    }

    [Theory]
    [InlineData("sample.docx")]
    [InlineData("sample.doc")]
    [InlineData("sample.pdf")]
    public void Word_and_pdf_keep_text_headings_and_images(string name)
    {
        using var book = Ebooks.Open(Path.Combine(AppContext.BaseDirectory, "Samples", name));
        var blocks = Blocks(book);
        Assert.Equal(["Kapitel 1 Über ўсё", "Section & more", "Kapitel 2 Über ўсё", "Section & more"],
            blocks.Where(b => b.Kind == BlockKind.Heading).Select(b => b.Text));
        Assert.Contains(blocks, b => b.Text.EndsWith("first point"));
        Assert.Contains(blocks, b => b.Text.EndsWith("second bold italic"));
        Assert.Contains(blocks, b => b.Text == "LASTWORD2");
        Assert.Contains(blocks, b => b.Text.Contains("A2") && b.Text.Contains("B2"));
        Assert.True(blocks.Count(b => b.Text.Length > 300) >= 10, "long paragraphs stay in one piece");

        // each entry of the contents leads to its place
        Assert.Equal(4, book.Toc.Count);
        Assert.All(book.Toc, t => Assert.True(t.Section == null || book.LoadChapter(t.ChapterIndex).Anchors.ContainsKey(t.Section)));

        if (name.EndsWith(".doc")) return;
        var image = blocks.Single(b => b.Kind == BlockKind.Image);
        Assert.Contains(book.GetImage(0, image.ImageSrc!)!.Value.Data[0], new byte[] { 0x89, 0xFF }); // PNG or JPEG
    }

    [Fact]
    public void Markdown_has_a_title_contents_tasks_and_only_local_images()
    {
        Write("pic.png", [1, 2, 3]);
        var md = "# My *notes*\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n- [x] done\n- [ ] open\n\n## Code\n\n```cs\nvar a = 1;\n\nvar b = \"<h1>no</h1>\";\n```\n\n![p](pic.png)\n";
        using var book = Ebooks.Open(Write("n.md", Encoding.UTF8.GetBytes(md)));
        Assert.Equal("My notes", book.Meta.Title);
        Assert.Equal(["My notes", "  Code"], book.Toc.Select(t => t.Label));
        var blocks = Blocks(book);
        Assert.Contains(blocks, b => b.Text == "1 | 2");
        Assert.Contains(blocks, b => b.Text.StartsWith('☑') && b.Text.EndsWith("done"));
        Assert.Contains(blocks, b => b.Text.StartsWith('☐') && b.Text.EndsWith("open"));
        Assert.Equal("var a = 1;\n\nvar b = \"<h1>no</h1>\";", blocks.Single(b => b.Kind == BlockKind.Pre).Text);
        Assert.Equal([1, 2, 3], book.GetImage(0, "pic.png")!.Value.Data);
        foreach (var src in new[] { "https://example.com/p.png", @"\\server\share\p.png", "//server/share/p.png", @"C:\p.png", "none.png" })
            Assert.Null(book.GetImage(0, src));
    }

    [Theory]
    [InlineData(65001, "Гэта добрая кніга пра ўсё")]
    [InlineData(1200, "Гэта добрая кніга пра ўсё")]
    [InlineData(1251, "Гэта добрая кніга пра ўсё, і яна не вельмі доўгая")]
    [InlineData(20866, "Это хорошая книга обо всём, и она не очень длинная")]
    [InlineData(866, "Это хорошая книга обо всём, и она не очень длинная")]
    [InlineData(1252, "Größe, Straße und schöne Bücher über Österreich")]
    public void Text_encodings_are_found(int codePage, string text)
    {
        var enc = Encoding.GetEncoding(codePage);
        Assert.Equal(text, TextBook.DecodeText([.. enc.GetPreamble(), .. enc.GetBytes(text)]));
    }

    [Fact]
    public void Text_lines_become_paragraphs()
    {
        var line = string.Join(' ', Enumerable.Repeat("words", 11)); // 65 letters
        var wrapped = Txt($"Chapter 1\n\n{line}\n{line}\nend.\n   {line}\n{line}\n\n{line}\n{line}\n");
        Assert.Equal(BlockKind.Heading, wrapped[0].Kind);
        Assert.Equal([$"{line} {line} end.", $"{line} {line}", $"{line} {line}"], wrapped.Skip(1).Select(b => b.Text));

        var full = $"{line} {line} {line}";
        Assert.Equal(["Глава 2", full, "- Да.", full], Txt($"Глава 2\n{full}\n- Да.\n{full}").Select(b => b.Text));

        var shortLines = Txt("milk\n  bread  2\n\neggs <b>");
        Assert.Equal(["milk", "bread\u00A0\u00A02", "eggs <b>"], shortLines.Select(b => b.Text));
        Assert.False(shortLines[0].GapAfter);
        Assert.Empty(Txt(""));
    }

    [Fact]
    public void Long_texts_are_cut_at_headings()
    {
        var text = new StringBuilder();
        for (int i = 1; i <= 6; i++) text.Append($"Chapter {i}\n\n").Append(string.Join(' ', Enumerable.Repeat("word", 5000))).Append("\n\n");
        using var book = Ebooks.Open(Write("long.txt", Encoding.UTF8.GetBytes(text.ToString())));
        Assert.True(book.ChapterCount > 1);
        Assert.Equal(6, book.Toc.Count);
        Assert.All(book.Toc, t => Assert.Contains(t.Section!, book.LoadChapter(t.ChapterIndex).Anchors.Keys));
        Assert.Equal(6 * 5001, Blocks(book).Sum(b => b.Text.Split(' ').Length) - 6);
    }

    [Theory]
    [InlineData("a.pdf", "%PDF-1.4 broken")]
    [InlineData("b.docx", "PK broken")]
    [InlineData("c.doc", "{\\rtf1 text}")]
    [InlineData("d.doc", "\u00D0\u00CF\u0011\u00E0\u00A1\u00B1\u001A\u00E1 broken")]
    public void Damaged_files_give_a_clear_error(string name, string content) =>
        Assert.Throws<BookException>(() => Ebooks.Open(Write(name, Encoding.Latin1.GetBytes(content))));

    [Fact]
    public void Folder_scan_skips_the_ignored_types()
    {
        Write("a.txt", []);
        Write("b.pdf", []);
        Write("c.MD", []);
        using var lib = new Data.Library(Path.Combine(_dir, "folio.db")) { ScanIgnore = ["txt", ".md"] };
        lib.AddFolder(_dir);
        Assert.Equal(["b.pdf"], lib.ScanTargets().Select(Path.GetFileName));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
