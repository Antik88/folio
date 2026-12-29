using System.IO.Compression;
using System.Net;
using System.Text;
using Folio.Formats;

namespace Folio.Tests;

/// <summary><c>folio --catalog</c> with a local server in place of Gutenberg and Calibre.</summary>
public sealed class CatalogTests : IDisposable
{
    const string Books = "type=\"application/atom+xml;profile=opds-catalog\"", Get = "rel=\"http://opds-spec.org/acquisition\"";
    readonly string _dir = Directory.CreateTempSubdirectory("folio-catalog").FullName;
    readonly HttpListener _server = new();
    readonly Dictionary<string, (int Status, byte[] Data)> _pages = new();
    readonly List<string> _added = [], _asked = [];
    readonly string _url;

    public CatalogTests()
    {
        int port;
        using (var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) // the OS picks a free port
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }
        _url = $"http://localhost:{port}";
        _server.Prefixes.Add(_url + "/");
        _server.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await _server.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                lock (_asked) _asked.Add(c.Request.RawUrl!);
                var (status, data) = _pages.GetValueOrDefault(c.Request.RawUrl!, (404, []));
                c.Response.StatusCode = status;
                c.Response.Close(data, true);
            }
        });
        Page("/opds", $"""
            <title>My library</title>
            <link rel="search" type="application/atom+xml" href="/opds/search/%7BsearchTerms%7D"/>
            <link rel="next" {Books} href="/opds?offset=2"/>
            <entry><title>By author</title><content type="text">2 authors</content><link {Books} href="/opds/authors"/></entry>
            <entry>
              <title>The
                Trial&#x9b;31m</title>
              <author><name>Franz Kafka</name></author>
              <link {Get} type="application/x-mobipocket-ebook" href="/get/trial.mobi"/>
              <link {Get} type="application/epub+zip" length="10" href="/get/small"/>
              <link {Get} type="application/epub+zip" length="900" href="/get/large"/>
              <link rel="http://opds-spec.org/image" type="image/jpeg" href="/cover"/>
            </entry>
            <entry><title>Only to buy</title><link rel="http://opds-spec.org/acquisition/buy" type="application/epub+zip" href="/buy"/></entry>
            """);
        Page("/opds?offset=2", $"<title>Page two</title><entry><title>Audio only</title><link {Get} type=\"audio/mpeg\" href=\"/a\"/></entry>");
        _pages["/get/large"] = (200, Epub("Der Process"));
        _pages["/get/small"] = (200, Epub("Without pictures"));
    }

    public void Dispose()
    {
        _server.Close();
        Directory.Delete(_dir, true);
    }

    void Page(string address, string feed, string root = "feed") =>
        _pages[address] = (200, Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><{root} xmlns=\"http://www.w3.org/2005/Atom\">{feed}</{root}>"));

    static byte[] Epub(string title)
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
            Add("META-INF/container.xml", "<container xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles><rootfile full-path=\"c.opf\"/></rootfiles></container>");
            Add("c.opf", $"<package xmlns=\"http://www.idpf.org/2007/opf\"><metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:title>{title}</dc:title></metadata>"
                + "<manifest><item id=\"a\" href=\"a.html\" media-type=\"application/xhtml+xml\"/></manifest><spine><itemref idref=\"a\"/></spine></package>");
            Add("a.html", "<html><body><p>Text</p></body></html>");
        }
        return file.ToArray();
    }

    (int Result, string Output) Run(string typed, params string[] args)
    {
        var output = new StringWriter();
        int result = Libraries.AddOn<ICatalog>("opds").Run(args, _dir, new StringReader(typed), output, _added.Add);
        return (result, output.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Lists_what_folio_can_open()
    {
        var (result, output) = Run("", _url + "/opds");
        Assert.Equal(0, result);
        Assert.Contains("\nMy library\n1 By author - 2 authors\n2 The Trial31m - Franz Kafka [mobi epub]\n\nNumber", output);
        Assert.DoesNotContain("Only to buy", output);
    }

    [Fact]
    public void Downloads_the_largest_epub_once()
    {
        var (result, output) = Run("2\n2\nq\n", _url + "/opds");
        Assert.Equal(0, result);
        var file = Path.Combine(_dir, "The Trial31m - Franz Kafka.epub");
        Assert.Equal([file, file], _added);
        Assert.Contains("Added to the library: " + file, output);
        Assert.Contains("You already have it: " + file, output);
        Assert.Equal([file], Directory.GetFiles(_dir));
        Assert.Equal("Der Process", Ebooks.ReadMetadata(file).Title);
        // another book with the same name
        _pages["/get/large"] = (200, Epub("Another edition"));
        Run("2\n", _url + "/opds");
        Assert.EndsWith("Kafka (2).epub", _added[^1]);
    }

    [Fact]
    public void Next_back_and_a_wrong_number()
    {
        var (_, output) = Run("n\nb\nb\n9\n", _url + "/opds");
        Assert.Contains("Page two\nNothing here.\n", output);
        Assert.Equal(2, output.Split("My library").Length - 1);
        Assert.Contains("Not in the list: b", output);
        Assert.Contains("Not in the list: 9", output);
    }

    [Fact]
    public void Searches_with_the_address_of_the_catalog()
    {
        Page("/opds/search/der%20proze%C3%9F", "<title>Found</title>");
        Assert.Contains("Found\nNothing here.", Run("", _url + "/opds", "der", "prozeß").Output);
        Assert.Contains("Found\nNothing here.", Run("/der prozeß\n", _url + "/opds").Output);

        Page("/described", "<title>D</title><link rel=\"search\" type=\"application/opensearchdescription+xml\" href=\"/osd.xml\"/>");
        Page("/osd.xml", "<Url type=\"text/html\" template=\"/no?q={searchTerms}\"/><Url type=\"application/atom+xml\" template=\"/yes?q={searchTerms}\"/>", "OpenSearchDescription");
        Page("/yes?q=a%26b", "<title>Described</title>");
        Assert.Contains("Described\n", Run("", _url + "/described", "a&b").Output);
    }

    [Fact]
    public void A_page_with_the_editions_of_one_book_downloads_it()
    {
        Page("/list", $"<title>Results</title><entry><title>T</title><content type=\"text\">A</content><link rel=\"subsection\" {Books} href=\"/book\"/></entry>");
        string Edition(string file, int length) => $"<entry><title>T/../x</title><link {Get} type=\"application/epub+zip\" length=\"{length}\" href=\"/get/{file}\"/><link rel=\"related\" {Books} href=\"/list\"/></entry>";
        Page("/book", "<title>T</title>" + Edition("small", 1) + Edition("large", 2));
        var (_, output) = Run("1\n", _url + "/list");
        Assert.Contains("1 T - A\n", output);
        Assert.Equal("Der Process", Ebooks.ReadMetadata(Assert.Single(_added)).Title);
        Assert.Equal(_dir, Path.GetDirectoryName(_added[0])); // the name cannot leave the folder
    }

    [Fact]
    public void Errors_keep_the_list_and_leave_no_file()
    {
        _pages["/get/large"] = (200, Encoding.UTF8.GetBytes("<html>Try later</html>"));
        var (result, output) = Run("2\n1\n", _url + "/opds");
        Assert.Equal(1, result);
        Assert.Equal(2, output.Split("ERROR: ").Length - 1);
        Assert.Empty(_added);
        Assert.Empty(Directory.GetFiles(_dir));

        _pages["/private"] = (401, []);
        Assert.Contains("needs a login", Run("", _url + "/private").Output);
        _pages["/page"] = (200, Encoding.UTF8.GetBytes("<!doctype html><p>A web page"));
        Assert.Equal((1, "ERROR: this page is not an OPDS catalog\n"), Run("", _url + "/page"));
        Assert.Equal(1, Run("", _url + "/opds?offset=2", "word").Result);
    }
}
