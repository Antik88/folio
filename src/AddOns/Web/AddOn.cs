using System.Text.RegularExpressions;
using Folio.Formats;

namespace Folio;

/// <summary>Web pages, HTML files, and the HTML that a converter prints.</summary>
sealed class AddOn : IAddOn
{
    public IEbook Open(string path, byte[]? converted)
    {
        if (Ebooks.IsUrl(path)) return UrlBook.Open(path);
        var html = Ebooks.DecodeMarkup(converted ?? File.ReadAllBytes(path));
        return new TextBook(path, NotText.Replace(html, ""), WebArticle.ReadMeta(html));
    }

    public BookMeta? ReadMeta(string path) => WebArticle.ReadMeta(Ebooks.DecodeMarkup(File.ReadAllBytes(path)));

    /// <summary>Scripts can contain headings. The end of the head is optional, so its tags go and its contents stay.</summary>
    static readonly Regex NotText = new(@"<!--.*?-->|<(script|style|title)\b[^>]*(?<!/)>.*?</\1\s*>|</?head\b[^>]*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
