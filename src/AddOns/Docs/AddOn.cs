using Folio.Formats;

namespace Folio;

/// <summary>DOCX, DOC, TXT, and the text that a converter prints.</summary>
sealed class AddOn : IAddOn
{
    public IEbook Open(string path, byte[]? converted)
    {
        var data = converted ?? File.ReadAllBytes(path);
        if (converted != null || Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            return new TextBook(path, PlainText.ToHtml(TextBook.DecodeText(data)));
        // Word opens files whatever their extension says, so there are .doc files with something else inside
        if (data.AsSpan().StartsWith("PK"u8))
        {
            var docx = new DocxReader(data);
            return new TextBook(path, docx.Html, docx.Meta, docx.Image);
        }
        if (data.AsSpan().StartsWith(DocReader.Signature)) return new TextBook(path, DocReader.ToHtml(data));
        if (data.AsSpan().StartsWith("{\\rtf"u8)) throw new BookException("This is an RTF file. Save it as DOCX to read it.");
        return new TextBook(path, Ebooks.DecodeMarkup(data)); // a web page saved as .doc
    }

    public BookMeta? ReadMeta(string path) => Open(path, null).Meta;
}
