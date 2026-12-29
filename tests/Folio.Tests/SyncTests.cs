using Folio.Data;
using Folio.Formats;

namespace Folio.Tests;

/// <summary>Two libraries with one shared folder, in place of two computers.</summary>
public sealed class SyncTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("folio-sync").FullName;
    readonly string _shared;
    readonly Library _a, _b;
    readonly string _bookA, _bookB;

    public SyncTests()
    {
        _shared = Directory.CreateDirectory(Path.Combine(_dir, "shared")).FullName;
        (_a, _bookA) = Computer("a", "book.epub");
        (_b, _bookB) = Computer("b", "Other name.epub");
    }

    public void Dispose()
    {
        _a.Dispose();
        _b.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    (Library, string Key) Computer(string name, string book)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, name)).FullName, book);
        File.WriteAllText(path, "the same content");
        var lib = new Library(Path.Combine(_dir, name, "folio.db")) { SyncFolder = _shared };
        lib.UpsertBook(path);
        return (lib, Library.PathKey(path));
    }

    static void Read(Library lib, string key, double progress, int chapter = 3, bool publish = true)
    {
        lib.SaveReadingState(key, lib.GetBook(key)!.Path, new ReadingState(chapter, 70, 12, 0.25), progress, new BookMeta("Title", "Author"));
        if (publish) lib.Publish(key);
    }

    [Fact]
    public void Continues_at_the_position_of_the_other_computer()
    {
        Assert.Null(_b.NewerPosition(_bookB));
        Read(_a, _bookA, 0.43);
        Assert.Null(_a.NewerPosition(_bookA)); // not its own position

        var offer = _b.NewerPosition(_bookB)!;
        Assert.Equal((Environment.MachineName, 43.0.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " %", "0.0 %"), (offer.Computer, offer.There, offer.Here));
        _b.Accept(_bookB, offer);
        Assert.Equal((3, 0.25), (_b.GetReadingState(_bookB)!.Chapter, _b.GetReadingState(_bookB)!.RelPctg));
        Assert.Equal((0.43, 0.43), (_b.ProgressOf(_bookB), _b.TotalOf(_bookB)));
        Assert.Null(_b.NewerPosition(_bookB));
        Assert.Null(_a.NewerPosition(_bookA)); // the same position does not come back

        Read(_b, _bookB, 0.6);
        Assert.Equal("60.0 %", _a.NewerPosition(_bookA)!.There);
        Assert.Equal(2, Directory.GetFiles(_shared).Length); // one file for each computer, and nothing else
        Assert.Null(_a.SyncError ?? _b.SyncError);
    }

    [Fact]
    public void Asks_once_after_no()
    {
        Read(_a, _bookA, 0.43);
        _b.Refuse(_bookB, _b.NewerPosition(_bookB)!);
        Assert.Null(_b.NewerPosition(_bookB));
        Assert.Null(_a.NewerPosition(_bookA)); // b did not read
        Read(_a, _bookA, 0.5);
        Assert.Equal("50.0 %", _b.NewerPosition(_bookB)!.There);
    }

    [Fact]
    public void An_opened_but_not_read_book_keeps_the_newer_position()
    {
        Read(_b, _bookB, 0.1, publish: false); // from before the sync
        Thread.Sleep(1100); // last_read has whole seconds
        Read(_a, _bookA, 0.43);
        Assert.Equal(("43.0 %", "10.0 %"), (_b.NewerPosition(_bookB)!.There, _b.NewerPosition(_bookB)!.Here));
        Assert.Null(_a.NewerPosition(_bookA));
    }

    [Fact]
    public void Asks_again_after_the_user_only_opened_the_book()
    {
        Read(_a, _bookA, 0.43);
        Assert.NotNull(_b.NewerPosition(_bookB));
        Thread.Sleep(1100); // last_read has whole seconds
        Read(_b, _bookB, 0, chapter: 0, publish: false); // the reader saves on exit
        Assert.Equal("43.0 %", _b.NewerPosition(_bookB)?.There);
        Assert.Null(_a.NewerPosition(_bookA));
    }

    [Fact]
    public void Finished_unread_and_reset_go_to_the_other_computer()
    {
        Read(_a, _bookA, 0.43);
        _b.Accept(_bookB, _b.NewerPosition(_bookB)!);

        _a.SetStatus(_bookA, Status.Finished);
        var offer = _b.NewerPosition(_bookB)!;
        Assert.Equal("finished", offer.There);
        _b.Accept(_bookB, offer);
        Assert.Equal(Status.Finished, _b.GetBook(_bookB)!.Status);
        Assert.NotNull(_b.GetBook(_bookB)!.FinishedAt);

        _a.ResetProgress(_bookA);
        _b.Accept(_bookB, _b.NewerPosition(_bookB)!);
        Assert.Null(_b.GetReadingState(_bookB));
        Assert.Null(_b.TotalOf(_bookB));
        Assert.Null(_b.GetBook(_bookB)!.FinishedAt);
    }

    [Fact]
    public void A_wrong_clock_does_not_hide_a_new_position()
    {
        Read(_a, _bookA, 0.43);
        var file = Directory.GetFiles(_shared).Single();
        File.WriteAllText(file, File.ReadAllText(file).Replace($"\"Time\": \"{DateTime.UtcNow.Year}", $"\"Time\": \"{DateTime.UtcNow.Year + 1}"));
        _b.Accept(_bookB, _b.NewerPosition(_bookB)!);
        Read(_b, _bookB, 0.6); // the clock of b is a year behind
        Assert.Equal("60.0 %", _a.NewerPosition(_bookA)!.There);
    }

    [Fact]
    public void Other_books_damaged_files_and_wrong_values()
    {
        File.WriteAllText(Path.Combine(_shared, "folio-half.json"), """{ "Computer": "X", "Books": { "ab""");
        File.WriteAllText(Path.Combine(_shared, "folio-null.json"), "null");
        File.WriteAllText(Path.Combine(_dir, "a", "book.epub"), "another content");
        Read(_a, _bookA, 0.43);
        Assert.Null(_b.NewerPosition(_bookB));

        File.WriteAllText(Path.Combine(_dir, "a", "book.epub"), "the same content");
        Read(_a, _bookA, 0.43);
        var offer = _b.NewerPosition(_bookB)!;
        (offer.Entry.Chapter, offer.Entry.Total, offer.Entry.Status) = (-5, 7, "?");
        _b.Accept(_bookB, offer);
        Assert.Equal((0, 1.0, (string?)null), (_b.GetReadingState(_bookB)!.Chapter, _b.TotalOf(_bookB), _b.GetBook(_bookB)!.StatusOverride));
    }

    [Fact]
    public void Says_when_the_folder_is_not_there_and_does_nothing_without_a_folder()
    {
        _a.SyncFolder = Path.Combine(_dir, "typo");
        Read(_a, _bookA, 0.43);
        Assert.Contains("does not exist", _a.SyncError);
        Assert.False(Directory.Exists(_a.SyncFolder));
        _a.SyncFolder = "";
        Read(_a, _bookA, 0.5);
        Assert.Null(_a.SyncError);
        Assert.Empty(Directory.GetFiles(_shared));
    }
}
