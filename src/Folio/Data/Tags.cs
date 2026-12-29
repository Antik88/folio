namespace Folio.Data;

/// <summary>Tags of a book: one line in the database, with commas between them.</summary>
public static class Tags
{
    /// <summary>Library catalogs write "Imaginary places -- Juvenile fiction", shops "FICTION / Fantasy".</summary>
    static readonly string[] Between = [",", ";", "\n", "--", " / "];

    public static List<string> Split(params IEnumerable<string?> texts) =>
        texts.SelectMany(t => (t ?? "").Normalize().Split(Between, StringSplitOptions.None))
            .Select(t => string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimStart('#').Trim())
            .Where(t => t.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Tags that a file contains. Some files have a sentence or a hundred search words there.</summary>
    public static string FromFile(IEnumerable<string>? tags) => string.Join(", ", Split(tags ?? []).Where(t => t.Length <= 50).Take(20));
}
