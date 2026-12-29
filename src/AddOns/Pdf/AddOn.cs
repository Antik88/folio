using Folio.Formats;

namespace Folio;

sealed class AddOn : IAddOn
{
    public IEbook Open(string path, byte[]? converted) => new PdfBook(path);
    public BookMeta? ReadMeta(string path) => PdfBook.ReadMeta(path);
}
