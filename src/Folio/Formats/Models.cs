namespace Folio.Formats;

/// <summary>Book metadata, same fields epy shows in its metadata window.</summary>
public sealed record BookMeta(
    string? Title = null,
    string? Creator = null,
    string? Description = null,
    string? Publisher = null,
    string? Date = null,
    string? Language = null,
    string? Format = null,
    string? Identifier = null,
    string? Source = null,
    IEnumerable<string>? Tags = null);

/// <summary>
/// A table-of-contents entry. <see cref="ChapterIndex"/> indexes the book's chapters
/// (spine items); <see cref="Section"/> is the value of an <c>id</c> (or <c>name</c>)
/// attribute inside that chapter's HTML, or null for the start of the chapter.
/// </summary>
public sealed record TocEntry(string Label, int ChapterIndex, string? Section);
