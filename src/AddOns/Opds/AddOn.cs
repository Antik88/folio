using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Folio.Formats;
using Folio.Text;

namespace Folio;

/// <summary><c>folio --catalog</c>: a numbered list of the books and categories in an OPDS catalog, and a prompt.</summary>
sealed class AddOn : ICatalog
{
    const string Gutenberg = "https://www.gutenberg.org/ebooks.opds/";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("folio");
        return http;
    }

    public int Run(string[] args, string folder, TextReader input, TextWriter output, Action<string> added)
    {
        bool other = args.Length > 0 && Ebooks.IsUrl(args[0]);
        var words = string.Join(' ', args.Skip(other ? 1 : 0));
        var pages = new Stack<string>();
        Feed? feed = null;
        int result = 0;

        // an error leaves the user on the page where they were
        void Try(Action action)
        {
            try
            {
                action();
                result = 0;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or XmlException or BookException or IOException or UnauthorizedAccessException)
            {
                output.WriteLine("ERROR: " + e switch
                {
                    HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "this catalog needs a login, which folio does not support",
                    XmlException => "this page is not an OPDS catalog",
                    TaskCanceledException => "the catalog does not answer",
                    _ => e.Message.ReplaceLineEndings(" "),
                });
                result = 1;
            }
        }
        void Open(string url)
        {
            var page = Read(url);
            if (AsOneBook(page) is { } book && feed != null)
            {
                Download(book, folder, output, added);
                return;
            }
            pages.Push(url);
            Show(feed = page, output);
        }
        void Search(string text) => Open(SearchAddress(feed!, pages.Peek()).Replace("{searchTerms}", Uri.EscapeDataString(text)));

        Try(() =>
        {
            var start = other ? args[0] : Gutenberg;
            if (words.Length == 0)
            {
                Open(start);
                return;
            }
            pages.Push(start);
            feed = Read(start);
            Search(words);
        });
        if (feed == null) return 1;

        while (true)
        {
            output.Write($"\nNumber, /words = search{(feed.Next != null ? ", n = next page" : "")}{(pages.Count > 1 ? ", b = back" : "")}, q = quit: ");
            var line = input.ReadLine()?.Trim();
            if (line is null or "q")
            {
                if (line == null) output.WriteLine();
                return result;
            }
            if (line.Length == 0) continue;
            if (int.TryParse(line, out int number) && number >= 1 && number <= feed.Entries.Count)
            {
                var entry = feed.Entries[number - 1];
                Try(() =>
                {
                    if (entry.Page != null) Open(entry.Page);
                    else Download(entry, folder, output, added);
                });
            }
            else if (line is ['/', _, ..]) Try(() => Search(line[1..]));
            else if (line == "n" && feed.Next != null) Try(() => Open(feed.Next));
            else if (line == "b" && pages.Count > 1)
                Try(() =>
                {
                    var page = Read(pages.ElementAt(1));
                    pages.Pop();
                    Show(feed = page, output);
                });
            else output.WriteLine($"Not in the list: {line}");
        }
    }

    static Feed Read(string url) => Get(url, Feed.Parse);

    static T Get<T>(string url, Func<Stream, Uri, T> parse)
    {
        using var reply = Http.GetAsync(url).GetAwaiter().GetResult();
        reply.EnsureSuccessStatusCode();
        using var body = reply.Content.ReadAsStream();
        return parse(body, reply.RequestMessage!.RequestUri!); // after a redirect, links start from the new address
    }

    static string SearchAddress(Feed feed, string page)
    {
        if (feed.Search != null) return feed.Search;
        // the search description of Gutenberg does not exist
        if (new Uri(page).Host.EndsWith("gutenberg.org")) return "https://www.gutenberg.org/ebooks/search.opds/?query={searchTerms}";
        return (feed.SearchDescription != null ? Get(feed.SearchDescription, Feed.ReadSearch) : null) ?? throw new BookException("this catalog has no search");
    }

    /// <summary>Gutenberg has a page for each book, with an entry for each edition (with and without pictures).</summary>
    static Entry? AsOneBook(Feed feed) => feed.Entries.Count > 0 && feed.Entries.All(e => e.Files.Count > 0 && e.Title == feed.Entries[0].Title)
        ? feed.Entries[0] with { Files = [.. feed.Entries.SelectMany(e => e.Files)] } : null;

    static void Show(Feed feed, TextWriter output)
    {
        int width = 100;
        try { if (Console.WindowWidth > 20) width = Console.WindowWidth - 1; } catch (IOException) { } // no terminal
        output.WriteLine("\n" + TextWidth.Fit(feed.Title, width, pad: false));
        if (feed.Entries.Count == 0) output.WriteLine("Nothing here.");
        int digits = feed.Entries.Count.ToString().Length;
        for (int i = 0; i < feed.Entries.Count; i++)
        {
            var e = feed.Entries[i];
            var formats = e.Files.Count > 0 ? $" [{string.Join(' ', e.Files.Select(f => f.Extension[1..]).Distinct())}]" : "";
            output.WriteLine($"{(i + 1).ToString().PadLeft(digits)} {TextWidth.Fit($"{e.Title}{(e.Author != null ? " - " + e.Author : "")}", width - digits - 1 - formats.Length, pad: false)}{formats}");
        }
    }

    static void Download(Entry book, string folder, TextWriter output, Action<string> added)
    {
        var file = Feed.Best(book.Files);
        output.WriteLine($"Downloading {book.Title} ({file.Extension[1..]})...");
        Directory.CreateDirectory(folder);
        var part = Path.Combine(folder, $".download-{Environment.ProcessId}{file.Extension}");
        try
        {
            using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
            using (var request = new HttpRequestMessage(HttpMethod.Get, file.Url))
            using (var reply = Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).GetAwaiter().GetResult())
            {
                reply.EnsureSuccessStatusCode();
                using var to = File.Create(part);
                reply.Content.CopyToAsync(to, limit.Token).GetAwaiter().GetResult();
            }
            // a server can send an error page in place of the book
            try { using var opened = Ebooks.Open(part); }
            catch (BookException e) when (e.AddOn != null) { } // folio offers the add-on when the user opens the book
            var path = Place(part, folder, FileName(book), file.Extension, out bool known);
            added(path);
            output.WriteLine($"{(known ? "You already have it" : "Added to the library")}: {path}");
        }
        finally { File.Delete(part); }
    }

    static string FileName(Entry book)
    {
        var name = book.Author != null ? $"{book.Title} - {book.Author}" : book.Title;
        name = Regex.Replace(name, @"[<>:""/\\|?*\p{C}]+", " ");
        if (name.Length > 120) name = name[..120];
        name = Regex.Replace(name, " +", " ").Trim(' ', '.');
        return name.Length > 0 ? name : "book";
    }

    /// <summary>Another book with the same name gets a number, and the same file does not come twice.</summary>
    static string Place(string part, string folder, string name, string extension, out bool known)
    {
        for (int i = 1; ; i++)
        {
            var path = Path.Combine(folder, name + (i > 1 ? $" ({i})" : "") + extension);
            known = File.Exists(path) && new FileInfo(path).Length == new FileInfo(part).Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(part));
            if (known) return path;
            if (File.Exists(path)) continue;
            File.Move(part, path);
            return path;
        }
    }
}
