using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Folio.Text;

namespace Folio.Formats;

/// <summary>A web page read as a one-chapter book.</summary>
public sealed partial class UrlBook : IEbook
{
    static readonly HttpClient Http = CreateClient();
    readonly string _html;

    public string Path { get; }
    public BookMeta Meta { get; }
    public int ChapterCount => 1;
    public IReadOnlyList<TocEntry> Toc { get; } = [];

    UrlBook(string url, string html)
    {
        Path = url;
        _html = html;
        var m = TitleRx().Match(html);
        Meta = new BookMeta(Title: m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null, Source: url);
    }

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("folio", "0.1"));
        c.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        return c;
    }

    public static UrlBook Open(string url)
    {
        using var response = Http.GetAsync(url).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        var bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        return new UrlBook(url, Ebooks.DecodeMarkup(bytes, response.Content.Headers.ContentType?.CharSet));
    }

    public Document LoadChapter(int index) => HtmlToDocument.Parse(_html);

    public (string Name, byte[] Data)? GetImage(int chapter, string src)
    {
        var uri = new Uri(new Uri(Path), src);
        var data = Http.GetByteArrayAsync(uri).GetAwaiter().GetResult();
        return (Ebooks.ImageName(uri.AbsolutePath, data), data);
    }

    public byte[]? GetCover() => null;
    public void Dispose() { }

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRx();
}
