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
            <package xmlns="http://www.idpf.org/2007/opf"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>T</dc:title></metadata>
            <manifest><item id="c" href="ch 1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c"/></spine></package>
            """);
        Add("OEBPS/ch 1.xhtml", "<html><body><p>text</p></body></html>");
        if (encryption != null) Add("META-INF/encryption.xml", $"""
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
            <enc:EncryptedData><enc:CipherData><enc:CipherReference URI="{encryption}"/></enc:CipherData></enc:EncryptedData></encryption>
            """);
        return path;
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
