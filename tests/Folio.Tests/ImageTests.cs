using Folio.Browser;
using Folio.Formats;
using Folio.Reading;
using Folio.Text;

namespace Folio.Tests;

public class ImageTests
{
    [Theory]
    [InlineData(800, 600, 80, 40, 80, 30)]  // as wide as the text
    [InlineData(600, 6000, 80, 20, 4, 20)]  // no higher than the page
    [InlineData(20, 10, 80, 40, 20, 5)]     // a small image is not enlarged
    [InlineData(1, 1, 80, 40, 1, 1)]
    [InlineData(5000, 1, 80, 40, 80, 1)]
    [InlineData(0, 0, 80, 40, 0, 0)]
    public void Image_size_in_cells(int w, int h, int maxCols, int maxRows, int cols, int rows) =>
        Assert.Equal((cols, rows), InlineImages.Fit(w, h, maxCols, maxRows));

    const string Html = "<p>one</p><img src=\"a.png\" alt=\"A  red\ncat\"/><p>two</p>";

    [Fact]
    public void An_image_takes_its_rows_and_no_letters()
    {
        var doc = HtmlToDocument.Parse(Html);
        var lay = Layout.Build(doc, 40, 3, imageCells: src => src == "a.png" ? (10, 4) : default);
        var image = lay.Lines.Where(l => l.Kind == LineKind.Image).ToList();
        Assert.Equal([0, 1, 2, 3], image.Select(l => l.ImageRow));
        Assert.All(image, l => Assert.Equal(("a.png", 3, (10, 4)), (l.ImageSrc, l.Chapter, l.ImageCells)));
        Assert.Equal(doc.Letters, lay.Lines.Sum(l => l.Letters));
        Assert.Equal(6, doc.Letters);
    }

    [Fact]
    public void Without_a_picture_there_is_one_row_with_the_alt_text()
    {
        var line = Assert.Single(Layout.Build(HtmlToDocument.Parse(Html), 40).Lines, l => l.Kind == LineKind.Image);
        Assert.Equal("[IMAGE: A red cat]", line.Text.Trim());
        line = Assert.Single(Layout.Build(HtmlToDocument.Parse(Html), 12).Lines, l => l.Kind == LineKind.Image);
        Assert.True(TextWidth.Of(line.Text) <= 12);
    }

    [Fact]
    public void Only_images_that_can_be_decoded_get_a_size()
    {
        var doc = HtmlToDocument.Parse(string.Concat(new[] { "ok.bmp", "huge.bmp", "a.svg", "a.webp", "none.png", "fails.png" }.Select(s => $"<img src=\"{s}\"/>")));
        using var images = new InlineImages(new FakeBook());
        images.Request([(0, doc)]);
        Assert.True(SpinWait.SpinUntil(() => images.Cells(0, "ok.bmp", 80, 40) != default, 5000));
        // the size queue is empty once every image was tried
        Assert.True(SpinWait.SpinUntil(() => FakeBook.Asked.Count == 6, 5000));
        Assert.Equal((10, 4), images.Cells(0, "ok.bmp", 80, 40));
        foreach (var src in FakeBook.Asked.Where(s => s != "ok.bmp")) Assert.Equal((0, 0), images.Cells(0, src, 80, 40));
    }

    [Fact]
    public void Webp_is_decoded()
    {
        var webp = Convert.FromBase64String("UklGRhwAAABXRUJQVlA4TA8AAAAvA0AAAAcQ/Y/+ByKi/wEA");
        Assert.Equal((4, 2), Browser.RgbImage.SizeOf(webp));
        var img = Browser.RgbImage.Decode(webp)!;
        Assert.Equal((4, 2, Tui.Style.Rgb(255, 0, 0)), (img.Width, img.Height, img.Pixel(3, 1)));
    }

    /// <summary>A picture of 1 × 1 with 8 bits: the header, a palette of 256 white colors and one row.</summary>
    static byte[] Bmp(int header, int colors, int? pixels = null, bool list = false)
    {
        int start = list ? 14 : 0, palette = start + 14 + header, end = palette + 256 * (header == 12 ? 3 : 4);
        var bmp = new byte[end + 4];
        bmp.AsSpan(palette, end - palette).Fill(255);
        void Number(int at, int value) => System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(start + at), value);
        if (list) "BA"u8.CopyTo(bmp);
        "BM"u8.CopyTo(bmp.AsSpan(start));
        Number(10, pixels ?? end);
        Number(14, header);
        if (header == 12) (bmp[start + 18], bmp[start + 20], bmp[start + 22], bmp[start + 24]) = (1, 1, 1, 8);
        else
        {
            (bmp[start + 18], bmp[start + 22], bmp[start + 26], bmp[start + 28]) = (1, 1, 1, 8);
            Number(46, colors);
        }
        return bmp;
    }

    [Theory]
    [InlineData(40, 256)]
    [InlineData(40, 0)]
    [InlineData(108, 256)]
    [InlineData(12, 0)] // the old header is short: the palette is where the others have the number of colors
    [InlineData(40, 256, true)]
    public void A_bmp_with_a_palette_is_decoded(int header, int colors, bool list = false)
    {
        var bmp = Bmp(header, colors, list: list);
        Assert.Equal((1, 1), Browser.RgbImage.SizeOf(bmp));
        Assert.Equal(Tui.Style.Rgb(255, 255, 255), Browser.RgbImage.Decode(bmp)!.Pixel(0, 0));
    }

    [Theory]
    [InlineData(10_000_000, 54 + 40_000_000)]
    [InlineData(0, 54 + 40_000_000)]
    [InlineData(-1, -1)]
    [InlineData(10_000_000, 68 + 40_000_000, true)]
    public void A_small_bmp_does_not_take_much_memory(int colors, int pixels, bool list = false)
    {
        var bmp = Bmp(40, colors, pixels, list);
        Browser.RgbImage.SizeOf(Bmp(40, 256)); // loads the add-on
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(Browser.RgbImage.SizeOf(bmp));
        Assert.Null(Browser.RgbImage.Decode(bmp));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000_000);
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("webp")]
    public void An_image_that_is_cut_off_shows_its_first_part(string format)
    {
        var whole = File.ReadAllBytes(System.IO.Path.Combine(AppContext.BaseDirectory, "Samples", "picture." + format)); // red
        foreach (var bytes in format == "bmp" ? [whole] : new[] { whole, whole[..(whole.Length * 9 / 10)] }) // the library refuses a BMP that is cut off
        {
            Assert.Equal((32, 48), RgbImage.SizeOf(bytes));
            var img = RgbImage.Decode(bytes);
            Assert.NotNull(img);
            Assert.InRange(img.Data[(5 * 32 + 5) * 3], 100, 200);
            Assert.InRange(img.Data[(5 * 32 + 5) * 3 + 1], 0, 80);
        }
    }

    [Fact]
    public void Text_over_a_picture_cuts_it_and_moving_it_sends_it_again()
    {
        var scr = new Tui.Screen(new Tui.Terminal());
        var pic = new Tui.Picture(new Browser.RgbImage(4, 2, new byte[4 * 2 * 3]), 10, 2);
        string Draw(int y, string over = "")
        {
            scr.Clear();
            for (int r = 0; r < 2; r++) scr.PutPicture(y + r, 3, pic, r);
            scr.Put(y, 6, over);
            return scr.Frame();
        }
        Assert.Contains($"\x1b[2;3H\x1b[0m {pic.Code(0, 0, 10)}", Draw(1));
        Assert.DoesNotContain("1337", Draw(1)); // nothing changed
        Assert.DoesNotContain("1337", Draw(1, "ab")); // the rest of the picture stays
        scr.Invalidate();
        var cut = Draw(1, "ab");
        Assert.Contains($"\x1b[2;3H\x1b[0m {pic.Code(0, 0, 3)}", cut);
        Assert.Contains($"\x1b[2;8H\x1b[0mb{pic.Code(0, 5, 5)}", cut);
        Assert.Contains($"\x1b[3;3H\x1b[0m {pic.Code(0, 0, 10)}", Draw(2));
    }

    sealed class FakeBook : IEbook
    {
        public static readonly System.Collections.Concurrent.ConcurrentBag<string> Asked = new();
        public string Path => "book.epub";
        public BookMeta Meta => new();
        public int ChapterCount => 1;
        public IReadOnlyList<TocEntry> Toc => [];
        public Document LoadChapter(int index) => new();
        public byte[]? GetCover() => null;
        public void Dispose() { }

        public (string Name, byte[] Data)? GetImage(int chapter, string src)
        {
            Asked.Add(src);
            return src switch
            {
                "ok.bmp" => (src, Bmp(8, 4)),
                "huge.bmp" => (src, Bmp(8, 4, 20_000)), // only the header is huge
                "a.svg" => (src, "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()),
                "a.webp" => (src, "RIFF\x10\0\0\0WEBPVP8 "u8.ToArray()),
                "none.png" => null,
                _ => throw new HttpRequestException("no connection"),
            };
        }

        static byte[] Bmp(int w, int h, int times = 1)
        {
            using var ms = new MemoryStream();
            using var b = new BinaryWriter(ms);
            b.Write("BM"u8);
            b.Write(54 + w * h * 3); b.Write(0); b.Write(54);
            b.Write(40); b.Write(w * times); b.Write(h * times); b.Write((short)1); b.Write((short)24);
            b.Write(new byte[24]);
            b.Write(new byte[w * h * 3]);
            return ms.ToArray();
        }
    }
}
