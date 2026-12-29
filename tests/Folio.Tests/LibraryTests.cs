using Folio.Data;
using SqliteConnection = Microsoft.Data.Sqlite.SqliteConnection;

namespace Folio.Tests;

public sealed class LibraryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "folio-tests-" + Guid.NewGuid().ToString("N"));
    readonly Library _lib;

    public LibraryTests()
    {
        Directory.CreateDirectory(_dir);
        _lib = new Library(Path.Combine(_dir, "folio.db"));
    }

    public void Dispose()
    {
        _lib.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    string Book(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, "x");
        return p;
    }

    [Theory]
    [InlineData(true, "chapaev")]
    [InlineData(true, "chapayev")]
    [InlineData(true, "1")]
    [InlineData(true, "void", "-", "pelevin")]
    [InlineData(false, "-")]
    [InlineData(false, "--chapaev")]
    [InlineData(false, "chapaev", "--foo")]
    [InlineData(false, "chapaef.epub")]
    [InlineData(false, "books/chapaev")]
    [InlineData(false, "books/chapaev", "and", "void.epub")]
    public void Wrong_options_and_paths_do_not_open_a_similar_book(bool opens, params string[] args)
    {
        var path = Book("chapaev.epub");
        _lib.SaveReadingState(Library.PathKey(path), path, new ReadingState(0, 80, 0), 0.1, new Formats.BookMeta("Chapaev and Void", "Pelevin"));
        Assert.Equal(opens ? path : null, Program.Resolve(_lib, args));
    }

    [Fact]
    public void Status_follows_progress_and_overrides()
    {
        var path = Book("a.epub");
        _lib.UpsertBook(path, "A", "Author");
        var key = Library.PathKey(path);
        Assert.Equal(Status.Unread, _lib.GetBook(key)!.Status);
        Assert.NotNull(_lib.GetBook(key)!.Added);

        _lib.SaveReadingState(key, path, new ReadingState(0, 80, 10, 0.1), 0.5, new Formats.BookMeta("A", "Author"));
        Assert.Equal(Status.Reading, _lib.GetBook(key)!.Status);

        _lib.SetStatus(key, Status.Finished);
        var b = _lib.GetBook(key)!;
        Assert.Equal(Status.Finished, b.Status);
        Assert.NotNull(b.FinishedAt);

        _lib.ResetProgress(key);
        b = _lib.GetBook(key)!;
        Assert.Equal(Status.Unread, b.Status);
        Assert.Null(_lib.GetReadingState(key));
    }

    [Fact]
    public void Sessions_finish_books_and_clear_unread_marks()
    {
        var path = Book("b.fb2");
        _lib.UpsertBook(path);
        var key = Library.PathKey(path);
        _lib.SetStatus(key, Status.Unread);
        _lib.RecordSession(key, DateTime.Now.AddMinutes(-30), 3, 0.1, 0.2); // too short: ignored
        Assert.Equal(0, _lib.GetBook(key)!.Sessions);
        _lib.RecordSession(key, DateTime.Now.AddMinutes(-30), 1800, 0.5, 0.995);
        var b = _lib.GetBook(key)!;
        Assert.Equal(1, b.Sessions);
        Assert.Null(b.StatusOverride);
        Assert.NotNull(b.FinishedAt);
        Assert.Single(_lib.SessionsFor(key));
    }

    [Fact]
    public void Reset_keeps_bookmarks_and_sessions()
    {
        var path = Book("r.epub");
        _lib.UpsertBook(path);
        var key = Library.PathKey(path);
        _lib.AddBookmark(key, "x", new ReadingState(1, 80, 5, 0.2));
        _lib.RecordSession(key, DateTime.Now, 60, 0, 0.1);
        _lib.ResetProgress(key);
        Assert.Single(_lib.Bookmarks(key));
        Assert.Single(_lib.SessionsFor(key));
    }

    [Fact]
    public void Delete_removes_one_book_and_keeps_its_sessions()
    {
        string[] keys = [.. new[] { "d1.epub", "d2.epub" }.Select(name =>
        {
            var path = Book(name);
            var key = Library.PathKey(path);
            _lib.SaveReadingState(key, path, new ReadingState(1, 80, 5, 0.2), 0.3, new Formats.BookMeta(name, "A"));
            _lib.AddBookmark(key, "x", new ReadingState(1, 80, 5, 0.2));
            _lib.RecordSession(key, DateTime.Now, 60, 0, 0.3);
            return key;
        })];
        _lib.DeleteBook(keys[0]);

        Assert.Null(_lib.GetBook(keys[0]));
        Assert.Null(_lib.GetReadingState(keys[0]));
        Assert.Empty(_lib.Bookmarks(keys[0]));
        Assert.Single(_lib.SessionsFor(keys[0]));
        Assert.Equal(120, _lib.DailySeconds().Values.Sum());

        Assert.Equal(0.3, _lib.GetBook(keys[1])!.Progress);
        Assert.NotNull(_lib.GetReadingState(keys[1]));
        Assert.Single(_lib.Bookmarks(keys[1]));
        Assert.Single(_lib.SessionsFor(keys[1]));
    }

    [Fact]
    public void Forget_waits_for_the_cover_thread_and_leaves_no_cache()
    {
        var covers = Path.Combine(_dir, "covers");
        var store = new Browser.CoverStore(covers);
        for (int i = 0; i < 50; i++)
        {
            var path = Book($"c{i}.epub");
            store.Prefetch(path, path, urgent: true);
            store.Forget(path);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            Assert.Empty(Directory.GetFiles(covers));
        }
    }

    [Fact]
    public void A_scan_replaces_the_tags_of_the_file_and_keeps_your_own()
    {
        var path = Book("tags.epub");
        var key = Library.PathKey(path);
        _lib.UpsertBook(path, "T");
        Assert.True(_lib.NeedsMetadata(path)); // folio did not read the tags yet
        _lib.UpsertBook(path, tags: Tags.FromFile(["Places -- Juvenile fiction", "Alice -- juvenile fiction", "Казка, #Fantasy", new string('x', 51)]));
        Assert.False(_lib.NeedsMetadata(path));
        Assert.Equal(["Places", "Juvenile fiction", "Alice", "Казка", "Fantasy"], _lib.GetBook(key)!.Tags);

        _lib.SetOwnTags(key, " to read,, FANTASY , To Read");
        _lib.UpsertBook(path, tags: "Fantasy, New");
        _lib.UpsertBook(path);
        Assert.Equal(["to read", "FANTASY", "New"], _lib.GetBook(key)!.Tags);
        _lib.SetOwnTags(key, "");
        _lib.UpsertBook(path, tags: "");
        Assert.Empty(_lib.GetBook(key)!.Tags);
        Assert.False(_lib.NeedsMetadata(path));
    }

    [Fact]
    public void A_database_from_before_the_tags_gets_them()
    {
        var file = Path.Combine(_dir, "old.db");
        var path = Book("old.epub");
        using (var lib = new Library(file)) lib.UpsertBook(path, "Old", tags: "");
        using (var db = new SqliteConnection("Data Source=" + file))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "ALTER TABLE books DROP COLUMN tags; ALTER TABLE books DROP COLUMN own_tags;";
            cmd.ExecuteNonQuery();
        }
        using var again = new Library(file);
        Assert.Equal("Old", Assert.Single(again.Books()).Title);
        Assert.True(again.NeedsMetadata(path));
    }

    [Fact]
    public void Not_finished_lasts_until_the_end_is_reached_again()
    {
        var path = Book("n.epub");
        _lib.UpsertBook(path);
        var key = Library.PathKey(path);
        _lib.SetStatus(key, Status.Reading);
        _lib.RecordSession(key, DateTime.Now, 60, 1, 1); // only looked at the last page
        Assert.Equal(Status.Reading, _lib.GetBook(key)!.StatusOverride);
        _lib.RecordSession(key, DateTime.Now, 60, 0.4, 1);
        Assert.Null(_lib.GetBook(key)!.StatusOverride);
        Assert.NotNull(_lib.GetBook(key)!.FinishedAt);
    }

    [Fact]
    public void Time_left_counts_only_real_reading()
    {
        var path = Book("e.epub");
        var key = Library.PathKey(path);
        void Read(double p, long? letters) => _lib.SaveReadingState(key, path, new ReadingState(0, 80, 10, 0.1), p, new Formats.BookMeta("E", "A"), letters: letters);
        double? Left() => _lib.GetBook(key)!.EtaSeconds;
        Read(0.6, null);
        Assert.Null(Left()); // the length is not known yet
        Read(0.6, 100_000);
        Assert.Equal(40_000 / 17.0, Left()!.Value, 1.0); // the usual speed of people
        _lib.RecordSession(key, DateTime.Now, 30, 0, 0.5);       // jumped to the middle
        _lib.RecordSession(key, DateTime.Now, 3600, 0.5, 0.504); // the book stayed open on one page
        Assert.Equal(40_000 / 17.0, Left()!.Value, 1.0);
        _lib.RecordSession(key, DateTime.Now, 1000, 0.5, 0.6);   // 10 letters per second
        Assert.Equal(4000, Left()!.Value, 1.0);
        Read(1, null);
        Assert.Null(Left());
    }

    [Fact]
    public void Unread_book_opened_at_its_end_is_not_finished_again()
    {
        var path = Book("u.epub");
        var key = Library.PathKey(path);
        _lib.SaveReadingState(key, path, new ReadingState(0, 80, 10, 1), 1, new Formats.BookMeta("U", "A"));
        _lib.SetStatus(key, Status.Unread);
        _lib.RecordSession(key, DateTime.Now, 60, 1, 1);
        Assert.Equal(Status.Reading, _lib.GetBook(key)!.Status);
        Assert.Null(_lib.GetBook(key)!.FinishedAt);
        _lib.RecordSession(key, DateTime.Now, 60, 0.2, 1);
        Assert.Equal(Status.Finished, _lib.GetBook(key)!.Status);
    }

    [Fact]
    public void Total_only_goes_down_with_a_reset()
    {
        var path = Book("t.epub");
        var key = Library.PathKey(path);
        void Read(double? now, double? total = null) =>
            _lib.SaveReadingState(key, path, new ReadingState(0, 80, 10, 0.1), now, new Formats.BookMeta("T", "A"), total);
        void Check(double? now, double? total, string status)
        {
            var b = _lib.GetBook(key)!;
            Assert.Equal((now, total, status), (b.Progress, b.Total, b.Status));
        }
        Read(null);
        Check(null, null, Status.Reading);
        Read(0.4);
        Read(0.2);
        Check(0.2, 0.4, Status.Reading);
        Read(0.3, total: 1); // was at the end and went back before the save
        _lib.RecordSession(key, DateTime.Now, 60, 0.9, 1);
        Check(0.3, 1, Status.Finished);
        _lib.ResetTotal(key);
        Check(0.3, 0.3, Status.Reading);
        Assert.Null(_lib.GetBook(key)!.FinishedAt);
        _lib.ResetProgress(key);
        Check(null, null, Status.Unread);
        Assert.Single(_lib.SessionsFor(key));
    }

    [Fact]
    public void A_finished_book_marked_unread_stays_unfinished_while_it_is_read_again()
    {
        var path = Book("again.epub");
        var key = Library.PathKey(path);
        _lib.SaveReadingState(key, path, new ReadingState(0, 80, 10, 0.1), 0.2, new Formats.BookMeta("G", "A"), 1);
        _lib.SetStatus(key, Status.Unread);
        _lib.RecordSession(key, DateTime.Now, 60, 0.1, 0.2);
        Assert.Equal(Status.Reading, _lib.GetBook(key)!.Status);
    }

    [Fact]
    public void An_older_database_starts_its_total_at_the_last_position()
    {
        var file = Path.Combine(_dir, "old.db");
        using (var db = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE books (key TEXT PRIMARY KEY, path TEXT NOT NULL, title TEXT, author TEXT, size INTEGER DEFAULT 0, mtime REAL DEFAULT 0,
                    added TEXT, hidden INTEGER DEFAULT 0, status TEXT, finished_at TEXT, last_read TEXT, progress REAL);
                INSERT INTO books (key, path, progress) VALUES ('a', 'a', 0.6), ('b', 'b', NULL);
                """;
            cmd.ExecuteNonQuery();
        }
        for (int i = 0; i < 2; i++)
            using (var lib = new Library(file))
            {
                Assert.Equal(0.6, lib.TotalOf("a"));
                Assert.Null(lib.TotalOf("b"));
                lib.SaveReadingState("a", "a", new ReadingState(0, 80, 1, 0.1), 0.1, new Formats.BookMeta("O", "A"));
            }
    }

    [Fact]
    public void A_database_with_large_pages_becomes_small_and_keeps_its_data()
    {
        var file = Path.Combine(_dir, "large.db");
        long before;
        List<(string, ReadingState)> marks;
        using (var lib = new Library(file))
        {
            lib.UpsertBook("http://a", "A", "B");
            foreach (var name in new[] { "z", "gone", "a", "m" }) lib.AddBookmark("a", name, new ReadingState(1, 80, 2, 0.5));
            lib.DeleteBookmark("a", "gone");
            lib.RecordSession("http://a", DateTime.Now, 60, 0.1, 0.2);
            marks = lib.Bookmarks("a");
        }
        Assert.Equal(1024, Pragma(file, "journal_mode=DELETE; PRAGMA page_size; PRAGMA page_size=4096; VACUUM"));
        before = new FileInfo(file).Length;

        // while another folio has the file open, it stays as it is and still works
        using (var other = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            other.Open();
            using var cmd = other.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL; BEGIN; SELECT COUNT(*) FROM books;";
            cmd.ExecuteNonQuery();
            using var lib = new Library(file);
            Assert.Equal(marks, lib.Bookmarks("a"));
            lib.SetMeta("k", "v");
        }
        Assert.Equal(4096, Pragma(file, "page_size"));

        using (var lib = new Library(file))
        {
            Assert.Equal(marks, lib.Bookmarks("a"));
            Assert.Equal("A", lib.GetBook("http://a")!.Title);
            Assert.Single(lib.SessionsFor("http://a"));
            Assert.Equal("v", lib.GetMeta("k"));
        }
        Assert.Equal(1024, Pragma(file, "page_size"));
        Assert.True(new FileInfo(file).Length < before / 2, $"{before} -> {new FileInfo(file).Length}");
    }

    [Fact]
    public void Values_come_back_from_sqlite_as_they_were()
    {
        using var db = new Sqlite(Path.Combine(_dir, "values.db"));
        Assert.Equal(2, db.Exec("CREATE TABLE t (a, b); INSERT INTO t VALUES ($a, 1), ($a, 2); -- end", ("$a", "")));
        foreach (var value in new object?[] { null, "", "Книга 'x' 📖\0end", long.MinValue, 0.1 })
        {
            Assert.Equal(2, db.Exec("UPDATE t SET a=$v", ("$v", value)));
            using var rows = db.Query("SELECT a FROM t WHERE b=$b", ("$b", 2));
            Assert.True(rows.Read());
            Assert.Equal(value, rows.GetValue(0));
            Assert.Equal(value == null, rows.IsNull(0));
            Assert.False(rows.Read());
        }
        Assert.Equal(1, Assert.Throws<SqliteException>(() => db.Exec("SELECT nothing")).Code);
        db.Exec("CREATE UNIQUE INDEX i ON t (b)");
        Assert.Equal(19, Assert.Throws<SqliteException>(() => db.Exec("INSERT INTO t VALUES (1, 2)")).Code);
        using (var rows = db.Query("SELECT NULL")) { rows.Read(); Assert.Throws<InvalidOperationException>(() => rows.GetDouble(0)); }
        Assert.Throws<InvalidOperationException>(() => db.Query("SELECT $missing"));
    }

    /// <summary>The last number that the statements return.</summary>
    static long Pragma(string file, string pragma)
    {
        using var db = new SqliteConnection($"Data Source={file};Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA " + pragma;
        long last = 0;
        using var rd = cmd.ExecuteReader();
        do while (rd.Read()) if (rd.GetValue(0) is long n) last = n; while (rd.NextResult());
        return last;
    }

    [Fact]
    public void Sessions_are_exported_as_csv()
    {
        var path = Book("x.epub");
        _lib.UpsertBook(path, "Вецер, \"ў\" полі", "Müller");
        _lib.RecordSession(Library.PathKey(path), new DateTime(2026, 12, 1, 10, 0, 0), 90, null, 0.25);
        var csv = Path.Combine(_dir, "s.csv");
        Assert.Equal(1, _lib.ExportSessions(csv));
        Assert.StartsWith("2026-12-01 10:00:00,90,,0.25,\"Вецер, \"\"ў\"\" полі\",Müller,", File.ReadAllLines(csv)[1]);
        Assert.Throws<IOException>(() => _lib.ExportSessions(csv));
    }

    [Fact]
    public void Bookmarks_are_unique_per_name()
    {
        var path = Book("c.epub");
        var key = Library.PathKey(path);
        Assert.True(_lib.AddBookmark(key, "x", new ReadingState(1, 80, 5, 0.2)));
        Assert.False(_lib.AddBookmark(key, "x", new ReadingState(2, 80, 5, 0.2)));
        Assert.Single(_lib.Bookmarks(key));
        _lib.DeleteBookmark(key, "x");
        Assert.Empty(_lib.Bookmarks(key));
    }

    [Fact]
    public void Imports_epy_and_epyl_data()
    {
        var epy = Path.Combine(_dir, "epy");
        Directory.CreateDirectory(epy);
        var book = Book("Книга.epub");
        using (var c = new SqliteConnection($"Data Source={Path.Combine(epy, "states.db")};Pooling=False"))
        {
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE reading_states (filepath TEXT PRIMARY KEY, content_index INTEGER, textwidth INTEGER, row INTEGER, rel_pctg REAL);
                CREATE TABLE library (last_read DATETIME DEFAULT (datetime('now','localtime')), filepath TEXT PRIMARY KEY, title TEXT, author TEXT, reading_progress REAL);
                CREATE TABLE bookmarks (id TEXT PRIMARY KEY, filepath TEXT, name TEXT, content_index INTEGER, textwidth INTEGER, row INTEGER, rel_pctg REAL);
                INSERT INTO reading_states VALUES ($p, 3, 80, 160, 0.54);
                INSERT INTO library VALUES ('2026-12-17 17:13:55', $p, 'Весенний снег', 'Мисима', 0.017);
                INSERT INTO bookmarks VALUES ('id1', $p, 'тут', 2, 80, 10, 0.25);
                """;
            cmd.Parameters.AddWithValue("$p", book);
            cmd.ExecuteNonQuery();
        }
        using (var c = new SqliteConnection($"Data Source={Path.Combine(epy, "library.db")};Pooling=False"))
        {
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE books (key TEXT PRIMARY KEY, path TEXT NOT NULL, title TEXT, author TEXT, size INTEGER DEFAULT 0, mtime REAL DEFAULT 0, added TEXT, hidden INTEGER DEFAULT 0, status TEXT, finished_at TEXT);
                CREATE TABLE sessions (id INTEGER PRIMARY KEY AUTOINCREMENT, key TEXT NOT NULL, started TEXT NOT NULL, seconds REAL NOT NULL, progress_start REAL, progress_end REAL);
                CREATE TABLE folders (path TEXT PRIMARY KEY);
                INSERT INTO books VALUES ($k, $p, NULL, NULL, 1, 0, '2026-12-01 10:00:00', 0, 'finished', '2026-12-10 10:00:00');
                INSERT INTO sessions (key, started, seconds, progress_start, progress_end) VALUES ($k, '2026-12-17 17:00:00', 600, 0.0, 0.017);
                INSERT INTO folders VALUES ($d);
                """;
            cmd.Parameters.AddWithValue("$k", Library.PathKey(book));
            cmd.Parameters.AddWithValue("$p", book);
            cmd.Parameters.AddWithValue("$d", _dir);
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var msg = _lib.ImportEpy(epy);
        Assert.Contains("1 books", msg);
        var b = _lib.GetBook(Library.PathKey(book))!;
        Assert.Equal("Весенний снег", b.Title);
        Assert.Equal(0.017, b.Progress);
        Assert.Equal(Status.Finished, b.Status);
        Assert.Equal(600, b.TimeSpent);
        Assert.Equal(new DateTime(2026, 12, 1, 10, 0, 0), b.Added);
        var rs = _lib.GetReadingState(Library.PathKey(book))!;
        Assert.Equal(3, rs.Chapter);
        Assert.Equal(0, rs.TextWidth); // "use the relative position"
        Assert.Equal(0.54, rs.RelPctg);
        Assert.Single(_lib.Bookmarks(Library.PathKey(book)));
        Assert.Single(_lib.Folders());

        // running it again does not duplicate anything
        _lib.ImportEpy(epy);
        Assert.Equal(1, _lib.GetBook(Library.PathKey(book))!.Sessions);
    }
}
