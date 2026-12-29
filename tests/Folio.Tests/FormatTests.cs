using System.IO.Compression;
using System.Net;
using System.Text;
using Folio.Formats;

namespace Folio.Tests;

public sealed class FormatTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("folio-formats-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    string Epub(string? encryption)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".epub");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
        Add("META-INF/container.xml", """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>""");
        Add("OEBPS/content.opf", """
            <package xmlns="http://www.idpf.org/2007/opf"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>T</dc:title><dc:subject>Fantasy fiction</dc:subject><dc:subject>A &amp; B</dc:subject></metadata>
            <manifest><item id="c" href="ch 1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c"/></spine></package>
            """);
        Add("OEBPS/ch 1.xhtml", "<html><body><p>text</p></body></html>");
        if (encryption != null) Add("META-INF/encryption.xml", $"""
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
            <enc:EncryptedData><enc:CipherData><enc:CipherReference URI="{encryption}"/></enc:CipherData></enc:EncryptedData></encryption>
            """);
        return path;
    }

    [Fact]
    public void Tags_come_from_the_file()
    {
        Assert.Equal("Fantasy fiction, A & B", Ebooks.ReadMetadata(Epub(null)).Tags);

        var fb2 = Path.Combine(_dir, "t.fb2");
        File.WriteAllText(fb2, "<FictionBook><description><title-info><genre>sf_fantasy</genre><genre>prose</genre><book-title>T</book-title><keywords>cats, dogs</keywords></title-info></description><body/></FictionBook>");
        Assert.Equal("sf fantasy, prose, cats, dogs", Ebooks.ReadMetadata(fb2).Tags);

        Assert.Equal("", Ebooks.ReadMetadata(Path.Combine(_dir, "missing.epub")).Tags);
    }

    [Theory]
    [InlineData("OEBPS/ch%201.xhtml", true)]
    [InlineData("OEBPS/fonts/a.otf", false)] // an obfuscated font does not lock the book
    [InlineData(null, false)]
    public void Epub_drm(string? encrypted, bool locked)
    {
        var path = Epub(encrypted);
        if (locked) Assert.Contains("DRM", Assert.Throws<BookException>(() => Ebooks.Open(path)).Message);
        else using (var book = Ebooks.Open(path)) Assert.Contains("text", book.LoadChapter(0).PlainText());
        File.Delete(path); // the file is closed, also after an error
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Local_html_keeps_all_text_but_no_scripts()
    {
        var path = Path.Combine(_dir, "page.html");
        // no </head> on purpose: the end of the head is optional
        File.WriteAllText(path, """
            <!doctype html><html><head><title>My Book</title><style>p{}</style><script>var x = "<h2>Not a chapter</h2>";</script>
            <body><h1>One</h1><p>first</p><h2>Two</h2><p>second</p></body></html>
            """);
        using var book = Ebooks.Open(path);
        Assert.Equal("My Book", book.Meta.Title);
        Assert.Equal(["One", "Two"], book.Toc.Select(t => t.Label.Trim()));
        var text = book.LoadChapter(0).PlainText();
        Assert.Contains("first", text);
        Assert.Contains("second", text);
        Assert.DoesNotContain("chapter", text);
        Assert.DoesNotContain("My Book", text);
    }

    [Theory]
    [InlineData("<h1>Head</h1><p>a &amp; b</p>", "a & b", 1)] // HTML
    [InlineData("a & b", "a & b", 0)] // text
    public void A_converter_opens_another_file_type(string printed, string expected, int headings)
    {
        var path = Path.Combine(_dir, "my book.xyz");
        File.WriteAllText(path, printed);
        Assert.False(Ebooks.IsSupported(path));
        try
        {
            Ebooks.Converters = new() { ["xyz"] = OperatingSystem.IsWindows() ? "cmd /c type {file}" : "cat", ["bad"] = "folio-no-such-program" };
            Assert.True(Ebooks.IsSupported(path));
            using var book = Ebooks.Open(path);
            Assert.Contains(expected, book.LoadChapter(0).PlainText());
            Assert.Equal(headings, book.Toc.Count);

            var bad = Path.ChangeExtension(path, ".bad");
            File.WriteAllText(bad, "x");
            Assert.Contains("folio-no-such-program", Assert.Throws<BookException>(() => Ebooks.Open(bad)).Message);
        }
        finally { Ebooks.Converters = new(); }
    }

    [Fact]
    public void A_value_stays_inside_its_argument()
    {
        string? Value(string name) => name == "text" ? "a \"b\" {file} & calc" : null;
        var psi = Reading.External.Command("dotnet \"two words\" --t={text} {other}", Value);
        Assert.Equal(["two words", "--t=a \"b\" {file} & calc", "{other}"], psi.ArgumentList);
        if (OperatingSystem.IsWindows()) // cmd.exe would run "calc"
            Assert.Throws<InvalidOperationException>(() => Reading.External.Command("cmd /c echo {text}", Value));
    }

    [Fact]
    public async Task Web_pages_use_the_charset_of_the_response()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string text = "Ў гэтым іншым свеце";
        using var server = new HttpListener();
        int port;
        using (var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) // the OS picks a free port
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        var reply = Task.Run(async () =>
        {
            var c = await server.GetContextAsync();
            c.Response.ContentType = "text/html; charset=\"windows-1251\"";
            c.Response.Close(Encoding.GetEncoding(1251).GetBytes($"<p>{text}</p>"), true);
        });
        using var book = await Task.Run(() => Ebooks.Open($"http://localhost:{port}/"));
        await reply;
        Assert.Contains(text, book.LoadChapter(0).PlainText());
    }
}
