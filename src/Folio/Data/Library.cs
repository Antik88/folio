using System.Globalization;
using System.Runtime.InteropServices;
using Folio.Formats;
using Microsoft.Data.Sqlite;

namespace Folio.Data;

public static class Status
{
    public const string Reading = "reading";
    public const string Unread = "unread";
    public const string Finished = "finished";
}

/// <summary>Where the reader is in a book (epy's ReadingState).</summary>
/// <param name="TextWidth">Single-column width. 0 or negative: Row belongs to another layout, use RelPctg.</param>
public sealed record ReadingState(int Chapter, int TextWidth, int Row, double? RelPctg = null, string? Section = null);

public sealed class Book
{
    public required string Key;
    public required string Path;
    public string? Title;
    public string? Author;
    public long Size;
    public DateTime? Added;
    public string? StatusOverride;
    public DateTime? FinishedAt;
    /// <summary>Where the reader is now.</summary>
    public double? Progress;
    /// <summary>The furthest point reached; only a reset lowers it.</summary>
    public double? Total;
    public DateTime? LastRead;
    public double TimeSpent;
    public int Sessions;
    public bool Exists = true;
    public double FinishedThreshold = 0.99;

    public string FileName => Ebooks.IsUrl(Path) ? Path : System.IO.Path.GetFileName(Path);
    public string DisplayTitle => !string.IsNullOrWhiteSpace(Title) ? Title.Trim() : StripExt(FileName);
    public string Format => Ebooks.FormatOf(Path);

    static string StripExt(string name)
    {
        if (name.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase)) return name[..^8];
        return System.IO.Path.GetFileNameWithoutExtension(name);
    }

    public string Status
    {
        get
        {
            if (StatusOverride is Data.Status.Finished or Data.Status.Unread or Data.Status.Reading) return StatusOverride;
            if (Total >= FinishedThreshold) return Data.Status.Finished;
            if (Progress != null || LastRead != null) return Data.Status.Reading;
            return Data.Status.Unread;
        }
    }

    /// <summary>Length of the text; null until the book was open once.</summary>
    public long? Letters;
    /// <summary>The reader's usual speed.</summary>
    public double LettersPerSecond;

    /// <summary>Estimated time to read from the current position to the end.</summary>
    public double? EtaSeconds => Letters is { } n && Status != Data.Status.Finished ? n * (1 - (Progress ?? 0)) / LettersPerSecond : null;
}

public sealed record SessionRow(DateTime Started, double Seconds, double? ProgressStart, double? ProgressEnd);

/// <summary>All of folio's state in one SQLite file: books, positions, bookmarks, sessions, folders.</summary>
public sealed class Library : IDisposable
{
    public int MinSessionSeconds { get; set; } = 5;
    readonly SqliteConnection _db;
    public double FinishedThreshold { get; set; } = 0.99;

    /// <summary>
    /// SQLite comes from the operating system, so the package does not carry it.
    /// The one in Windows has no 'localtime' (it gives NULL): use <see cref="Now"/> in SQL parameters.
    /// </summary>
    static Library()
    {
        NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_sqlite3).Assembly, (name, _, _) =>
            name != "sqlite3" ? 0 : NativeLibrary.Load(
                OperatingSystem.IsWindows() ? "winsqlite3.dll"
                : OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib"
                : "libsqlite3.so.0"));
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
    }

    public Library(string? file = null)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file ?? AppPaths.Database, Pooling = false }.ToString());
        _db.Open();
        SmallPages();
        Exec("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
        Exec("""
            CREATE TABLE IF NOT EXISTS books (
                key TEXT PRIMARY KEY,
                path TEXT NOT NULL,
                title TEXT,
                author TEXT,
                size INTEGER DEFAULT 0,
                mtime REAL DEFAULT 0,
                added TEXT,
                hidden INTEGER DEFAULT 0,
                status TEXT,
                finished_at TEXT,
                last_read TEXT,
                progress REAL,
                total REAL,
                letters INTEGER
            );
            CREATE TABLE IF NOT EXISTS reading_states (
                key TEXT PRIMARY KEY,
                chapter INTEGER NOT NULL,
                textwidth INTEGER NOT NULL,
                row INTEGER NOT NULL,
                rel_pctg REAL
            );
            CREATE TABLE IF NOT EXISTS bookmarks (
                key TEXT NOT NULL,
                name TEXT NOT NULL,
                chapter INTEGER NOT NULL,
                textwidth INTEGER NOT NULL,
                row INTEGER NOT NULL,
                rel_pctg REAL,
                PRIMARY KEY (key, name)
            );
            CREATE TABLE IF NOT EXISTS sessions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                key TEXT NOT NULL,
                started TEXT NOT NULL,
                seconds REAL NOT NULL,
                progress_start REAL,
                progress_end REAL
            );
            CREATE INDEX IF NOT EXISTS sessions_key ON sessions(key);
            CREATE TABLE IF NOT EXISTS folders (path TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS meta (k TEXT PRIMARY KEY, v TEXT);
            """);
        bool Has(string column) => Scalar<long>("SELECT COUNT(*) FROM pragma_table_info('books') WHERE name=$c", ("$c", column)) > 0;
        if (!Has("letters")) Exec("ALTER TABLE books ADD COLUMN letters INTEGER");
        // databases from before the total: start it at the last position
        if (!Has("total"))
            InTransaction(() => Exec("ALTER TABLE books ADD COLUMN total REAL; UPDATE books SET total=progress;"));
    }

    public void Dispose() => _db.Dispose();

    /// <summary>
    /// Every table and index takes at least one page, and most of them have little in them: 1 KB pages make a small file.
    /// An existing file changes its page size only in a VACUUM outside WAL mode.
    /// </summary>
    void SmallPages()
    {
        const int size = 1024;
        if (Scalar<long>("PRAGMA page_size") == size) return;
        try
        {
            _db.DefaultTimeout = 1; // seconds
            Exec($"PRAGMA journal_mode=DELETE; PRAGMA page_size={size}; VACUUM;");
        }
        catch (SqliteException) { } // another folio has the file open, or the disk is full: the file stays as it is, try the next time
        finally { _db.DefaultTimeout = 30; }
    }

    // ------------------------------------------------------------- helpers
    void Exec(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        cmd.ExecuteNonQuery();
    }

    int ExecCount(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        return cmd.ExecuteNonQuery();
    }

    SqliteCommand Cmd(string sql, params (string, object?)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    T? Scalar<T>(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        var v = cmd.ExecuteScalar();
        return v is null or DBNull ? default : (T)Convert.ChangeType(v, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture);
    }

    public static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    static string Iso(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    static DateTime? ParseDt(object? v)
    {
        if (v is not string s || s.Length == 0) return null;
        return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d) ? d : null;
    }

    static double? Dbl(object v) => v is DBNull ? null : Convert.ToDouble(v, CultureInfo.InvariantCulture);
    static string? Str(object v) => v is DBNull ? null : (string)v;

    public static string PathKey(string path)
    {
        if (Ebooks.IsUrl(path)) return path;
        var full = System.IO.Path.GetFullPath(path);
        return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? full.ToLowerInvariant() : full;
    }

    void InTransaction(Action body)
    {
        Exec("BEGIN");
        try
        {
            body();
            Exec("COMMIT");
        }
        catch
        {
            Exec("ROLLBACK");
            throw;
        }
    }

    public string? GetMeta(string k) => Scalar<string>("SELECT v FROM meta WHERE k=$k", ("$k", k));
    public void SetMeta(string k, string v) => Exec("INSERT OR REPLACE INTO meta VALUES ($k, $v)", ("$k", k), ("$v", v));

    // ------------------------------------------------------------- folders
    public List<string> Folders()
    {
        var r = new List<string>();
        using var cmd = Cmd("SELECT path FROM folders ORDER BY path");
        using var rd = cmd.ExecuteReader();
        while (rd.Read()) r.Add(rd.GetString(0));
        return r;
    }

    public string AddFolder(string folder)
    {
        folder = System.IO.Path.GetFullPath(ExpandHome(folder)).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        if (folder.EndsWith(':')) folder += System.IO.Path.DirectorySeparatorChar;
        if (!Directory.Exists(folder)) throw new ArgumentException($"not a directory: {folder}");
        Exec("INSERT OR IGNORE INTO folders VALUES ($p)", ("$p", folder));
        return folder;
    }

    public bool RemoveFolder(string folder)
    {
        folder = System.IO.Path.GetFullPath(ExpandHome(folder)).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        return ExecCount("DELETE FROM folders WHERE path=$p COLLATE NOCASE", ("$p", folder)) > 0;
    }

    public static string ExpandHome(string p) =>
        p == "~" || p.StartsWith("~/") || p.StartsWith("~\\")
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), p.Length > 2 ? p[2..] : "")
            : p;

    /// <summary>File types that a scan skips, such as "txt": a folder is full of notes and readme files.</summary>
    public List<string> ScanIgnore { get; set; } = [];

    /// <summary>Ebook files in the watched folders (recursive, hidden folders skipped).</summary>
    public List<string> ScanTargets()
    {
        var found = new List<string>();
        foreach (var folder in Folders())
        {
            var stack = new Stack<string>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir))
                        if (Ebooks.IsSupported(f) && !ScanIgnore.Any(x => f.EndsWith("." + x.TrimStart('.'), StringComparison.OrdinalIgnoreCase))) found.Add(f);
                    foreach (var d in Directory.EnumerateDirectories(dir))
                        if (!System.IO.Path.GetFileName(d).StartsWith('.')) stack.Push(d);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
            }
        }
        return found;
    }

    public bool NeedsMetadata(string path)
    {
        using var cmd = Cmd("SELECT size, mtime, title FROM books WHERE key=$k", ("$k", PathKey(path)));
        using var rd = cmd.ExecuteReader();
        if (!rd.Read()) return true;
        var fi = new FileInfo(path);
        double mtime = rd.IsDBNull(1) ? 0 : rd.GetDouble(1);
        return rd.GetInt64(0) != fi.Length || Math.Abs(mtime - MTime(fi)) > 1;
    }

    /// <summary>A new add-on can read files that had no title until now.</summary>
    public void ReadAgain() => Exec("UPDATE books SET mtime=0 WHERE title IS NULL");

    static double MTime(FileInfo fi) => (fi.LastWriteTimeUtc - DateTime.UnixEpoch).TotalSeconds;

    // --------------------------------------------------------------- books
    public void UpsertBook(string path, string? title = null, string? author = null, bool unhide = false)
    {
        var key = PathKey(path);
        long size = 0;
        double mtime = 0;
        if (!Ebooks.IsUrl(path) && File.Exists(path))
        {
            var fi = new FileInfo(path);
            size = fi.Length;
            mtime = MTime(fi);
        }
        Exec("""
            INSERT INTO books (key, path, title, author, size, mtime, added) VALUES ($k, $p, $t, $a, $s, $m, $now)
            ON CONFLICT(key) DO UPDATE SET
                path=excluded.path,
                title=COALESCE(excluded.title, books.title),
                author=COALESCE(excluded.author, books.author),
                size=excluded.size,
                mtime=excluded.mtime
            """, ("$k", key), ("$p", path), ("$t", title), ("$a", author), ("$s", size), ("$m", mtime), ("$now", Now()));
        if (unhide) Exec("UPDATE books SET hidden=0 WHERE key=$k", ("$k", key));
    }

    public void HideBook(string key) => Exec("UPDATE books SET hidden=1 WHERE key=$k", ("$k", key));
    public void UnhideBook(string key) => Exec("UPDATE books SET hidden=0 WHERE key=$k", ("$k", key));

    public void SetStatus(string key, string? status) =>
        Exec("UPDATE books SET status=$s, finished_at=$f WHERE key=$k",
            ("$s", status), ("$f", status == Status.Finished ? Now() : null), ("$k", key));

    /// <summary>Start a book again. Bookmarks and recorded sessions stay: they are the user's history.</summary>
    public void ResetProgress(string key)
    {
        Exec("DELETE FROM reading_states WHERE key=$k", ("$k", key));
        Exec("UPDATE books SET status=NULL, finished_at=NULL, last_read=NULL, progress=NULL, total=NULL WHERE key=$k", ("$k", key));
    }

    /// <summary>Lower the total to the current position, e.g. after a jump to the end.</summary>
    public void ResetTotal(string key) =>
        Exec("""
            UPDATE books SET total=progress,
                finished_at=CASE WHEN status IS NULL AND COALESCE(progress, 0) < $t THEN NULL ELSE finished_at END WHERE key=$k
            """, ("$t", FinishedThreshold), ("$k", key));

    /// <summary>Forget a book. Its recorded sessions stay: they are the user's history.</summary>
    public void DeleteBook(string key) => InTransaction(() =>
    {
        foreach (var table in new[] { "books", "reading_states", "bookmarks" })
            Exec($"DELETE FROM {table} WHERE key=$k", ("$k", key));
    });

    public List<Book> Books(bool includeHidden = false)
    {
        var stats = new Dictionary<string, (double total, int n, double sec, double letters)>();
        double allSec = 0, allLetters = 0;
        using (var cmd = Cmd("SELECT key, seconds, (progress_end - COALESCE(progress_start, 0)) * letters FROM sessions LEFT JOIN books USING (key)"))
        using (var rd = cmd.ExecuteReader())
            while (rd.Read())
            {
                var st = stats.TryGetValue(rd.GetString(0), out var s) ? s : default;
                double sec = rd.GetDouble(1), letters = Dbl(rd.GetValue(2)) ?? 0;
                st = (st.total + sec, st.n + 1, st.sec, st.letters);
                // only real reading: not a jump to the end, and not a book that stayed open on one page
                if (letters / sec is >= MinSpeed and <= MaxSpeed)
                {
                    st = (st.total, st.n, st.sec + sec, st.letters + letters);
                    allSec += sec;
                    allLetters += letters;
                }
                stats[rd.GetString(0)] = st;
            }
        double usual = allSec >= EnoughSeconds ? allLetters / allSec : DefaultSpeed;

        var result = new List<Book>();
        using (var cmd = Cmd($"SELECT key, path, title, author, size, added, status, finished_at, last_read, progress, total, letters FROM books{(includeHidden ? "" : " WHERE hidden=0")}"))
        using (var rd = cmd.ExecuteReader())
        {
            while (rd.Read())
            {
                var key = rd.GetString(0);
                var path = rd.GetString(1);
                stats.TryGetValue(key, out var st);
                result.Add(new Book
                {
                    Key = key,
                    Path = path,
                    Title = Str(rd.GetValue(2)),
                    Author = Str(rd.GetValue(3)),
                    Size = rd.IsDBNull(4) ? 0 : rd.GetInt64(4),
                    Added = ParseDt(rd.GetValue(5)),
                    StatusOverride = Str(rd.GetValue(6)),
                    FinishedAt = ParseDt(rd.GetValue(7)),
                    LastRead = ParseDt(rd.GetValue(8)),
                    Progress = Dbl(rd.GetValue(9)),
                    Total = Dbl(rd.GetValue(10)),
                    TimeSpent = st.total,
                    Sessions = st.n,
                    Letters = rd.IsDBNull(11) ? null : rd.GetInt64(11),
                    LettersPerSecond = st.sec >= EnoughSeconds ? st.letters / st.sec : usual,
                    Exists = Ebooks.IsUrl(path) || File.Exists(path),
                    FinishedThreshold = FinishedThreshold,
                });
            }
        }
        return result;
    }

    // letters per second (without spaces): about 30, 200 and 500 words per minute
    const double MinSpeed = 2.5, DefaultSpeed = 17, MaxSpeed = 42;
    const double EnoughSeconds = 600;

    public Book? GetBook(string key) => Books(includeHidden: true).FirstOrDefault(b => b.Key == key);

    /// <summary>Books that were opened and still exist, most recent first (epy's reading history).</summary>
    public List<Book> History() =>
        Books(includeHidden: true).Where(b => b.LastRead != null && b.Exists).OrderByDescending(b => b.LastRead).ToList();

    // ------------------------------------------------------ reading state
    public ReadingState? GetReadingState(string key)
    {
        using var cmd = Cmd("SELECT chapter, textwidth, row, rel_pctg FROM reading_states WHERE key=$k", ("$k", key));
        using var rd = cmd.ExecuteReader();
        if (!rd.Read()) return null;
        return new ReadingState(rd.GetInt32(0), rd.GetInt32(1), rd.GetInt32(2), rd.IsDBNull(3) ? null : rd.GetDouble(3));
    }

    public void SaveReadingState(string key, string path, ReadingState rs, double? progress, BookMeta meta, double? total = null, long? letters = null)
    {
        Exec("INSERT OR REPLACE INTO reading_states VALUES ($k, $c, $w, $r, $p)",
            ("$k", key), ("$c", rs.Chapter), ("$w", rs.TextWidth), ("$r", rs.Row), ("$p", rs.RelPctg));
        UpsertBook(path, Trim(meta.Title), Trim(meta.Creator));
        Exec("""
            UPDATE books SET last_read=$t, letters=COALESCE($l, letters), progress=COALESCE($p, progress),
                total=NULLIF(MAX(COALESCE(total, -1), COALESCE($p, -1), COALESCE($total, -1)), -1) WHERE key=$k
            """, ("$t", Now()), ("$p", progress), ("$total", total), ("$l", letters), ("$k", key));
    }

    static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : string.Join(' ', s.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ----------------------------------------------------------- bookmarks
    public List<(string Name, ReadingState State)> Bookmarks(string key)
    {
        var r = new List<(string, ReadingState)>();
        using var cmd = Cmd("SELECT name, chapter, textwidth, row, rel_pctg FROM bookmarks WHERE key=$k ORDER BY rowid", ("$k", key));
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
            r.Add((rd.GetString(0), new ReadingState(rd.GetInt32(1), rd.GetInt32(2), rd.GetInt32(3), rd.IsDBNull(4) ? null : rd.GetDouble(4))));
        return r;
    }

    /// <summary>False when a bookmark with that name exists.</summary>
    public bool AddBookmark(string key, string name, ReadingState rs)
    {
        try
        {
            Exec("INSERT INTO bookmarks VALUES ($k, $n, $c, $w, $r, $p)",
                ("$k", key), ("$n", name), ("$c", rs.Chapter), ("$w", rs.TextWidth), ("$r", rs.Row), ("$p", rs.RelPctg));
            return true;
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19)
        {
            return false;
        }
    }

    public void DeleteBookmark(string key, string name) =>
        Exec("DELETE FROM bookmarks WHERE key=$k AND name=$n", ("$k", key), ("$n", name));

    // ------------------------------------------------------------ sessions
    public double? ProgressOf(string key) => Scalar<double?>("SELECT progress FROM books WHERE key=$k", ("$k", key));
    public double? TotalOf(string key) => Scalar<double?>("SELECT total FROM books WHERE key=$k", ("$k", key));

    public void RecordSession(string key, DateTime started, double seconds, double? pStart, double? pEnd)
    {
        if (seconds < MinSessionSeconds) return;
        Exec("INSERT INTO sessions (key, started, seconds, progress_start, progress_end) VALUES ($k, $s, $sec, $a, $b)",
            ("$k", key), ("$s", Iso(started)), ("$sec", seconds), ("$a", pStart), ("$b", pEnd));
        // reading again drops a manual "unread" mark; the total of a book that was read before would make it
        // finished at once, so it is "reading" until the reader reaches the end again
        bool readBefore = Math.Max(TotalOf(key) ?? 0, pStart ?? 0) >= FinishedThreshold;
        bool reachedEnd = pEnd >= FinishedThreshold && (pStart ?? 0) < FinishedThreshold;
        Exec("UPDATE books SET status=$s WHERE key=$k AND status=$u",
            ("$s", readBefore && !reachedEnd ? Status.Reading : null), ("$k", key), ("$u", Status.Unread));
        if (!(pEnd >= FinishedThreshold)) return;
        // reading up to the end overrides an old "not finished" mark; reopening the last page does not
        if ((pStart ?? 0) < FinishedThreshold)
            Exec("UPDATE books SET status=NULL WHERE key=$k AND status=$r", ("$k", key), ("$r", Status.Reading));
        // reaching the end of a book marks it finished (once)
        Exec("UPDATE books SET finished_at=$now WHERE key=$k AND finished_at IS NULL AND (status IS NULL OR status=$f)",
            ("$k", key), ("$f", Status.Finished), ("$now", Now()));
    }

    public List<SessionRow> SessionsFor(string key, int limit = 10)
    {
        var r = new List<SessionRow>();
        using var cmd = Cmd("SELECT started, seconds, progress_start, progress_end FROM sessions WHERE key=$k ORDER BY started DESC LIMIT $l", ("$k", key), ("$l", limit));
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
            r.Add(new SessionRow(ParseDt(rd.GetValue(0)) ?? DateTime.MinValue, rd.GetDouble(1), Dbl(rd.GetValue(2)), Dbl(rd.GetValue(3))));
        return r;
    }

    /// <summary>Every recorded session as CSV; returns how many there are. Never overwrites a file.</summary>
    public int ExportSessions(string file)
    {
        static string Q(string? s) => s != null && s.AsSpan().IndexOfAny("\",\r\n") >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s ?? "";
        int n = 0;
        // the BOM makes Excel read Cyrillic titles and umlauts correctly
        using var w = new StreamWriter(new FileStream(System.IO.Path.GetFullPath(ExpandHome(file)), FileMode.CreateNew), new System.Text.UTF8Encoding(true));
        w.WriteLine("started,seconds,progress_start,progress_end,title,author,path");
        using var cmd = Cmd("""
            SELECT s.started, s.seconds, s.progress_start, s.progress_end, b.title, b.author, COALESCE(b.path, s.key)
            FROM sessions s LEFT JOIN books b ON b.key=s.key ORDER BY s.started
            """);
        using var rd = cmd.ExecuteReader();
        for (; rd.Read(); n++)
            w.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{rd.GetString(0)},{rd.GetDouble(1):0},{Dbl(rd.GetValue(2)):0.####},{Dbl(rd.GetValue(3)):0.####},{Q(Str(rd.GetValue(4)))},{Q(Str(rd.GetValue(5)))},{Q(rd.GetString(6))}"));
        return n;
    }

    /// <summary>Reading time per day, for all recorded days. A session counts for the day it started.</summary>
    public Dictionary<DateOnly, double> DailySeconds()
    {
        var r = new Dictionary<DateOnly, double>();
        using var cmd = Cmd("SELECT date(started) d, SUM(seconds) FROM sessions WHERE d IS NOT NULL GROUP BY d");
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
            if (DateOnly.TryParse(rd.GetString(0), CultureInfo.InvariantCulture, out var d)) r[d] = rd.GetDouble(1);
        return r;
    }

    // ------------------------------------------------------------- import
    /// <summary>
    /// Bring over epy's positions, history and bookmarks (states.db) and epyl's
    /// folders, marks and sessions (library.db). Safe to run again: existing data wins.
    /// </summary>
    public string ImportEpy(string epyDir)
    {
        int books = 0, states = 0, marks = 0, sessions = 0, folders = 0;

        var states_db = System.IO.Path.Combine(epyDir, "states.db");
        if (File.Exists(states_db))
        {
            // ATTACH is not allowed inside a transaction, so: attach, begin, commit, detach
            Exec("ATTACH DATABASE $f AS epy", ("$f", states_db));
            try
            {
                InTransaction(() =>
                {
                    var rows = new List<(string fp, string? t, string? a, string? lr, double? p)>();
                    using (var cmd = Cmd("SELECT filepath, title, author, last_read, reading_progress FROM epy.library"))
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read())
                            rows.Add((rd.GetString(0), Str(rd.GetValue(1)), Str(rd.GetValue(2)), Str(rd.GetValue(3)), Dbl(rd.GetValue(4))));
                    foreach (var (fp, t, a, lr, p) in rows)
                    {
                        UpsertBook(fp, t, a);
                        Exec("UPDATE books SET last_read=COALESCE(last_read, $lr), progress=COALESCE(progress, $p), total=COALESCE(total, $p) WHERE key=$k",
                            ("$lr", lr), ("$p", p), ("$k", PathKey(fp)));
                        books++;
                    }

                    // epy wraps text differently, so keep only the relative position (textwidth 0 = "use rel_pctg")
                    var rstates = new List<(string fp, int ci, double? pct)>();
                    using (var cmd = Cmd("SELECT filepath, content_index, rel_pctg FROM epy.reading_states"))
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read()) rstates.Add((rd.GetString(0), rd.GetInt32(1), Dbl(rd.GetValue(2))));
                    foreach (var (fp, ci, pct) in rstates)
                        states += ExecCount("INSERT OR IGNORE INTO reading_states VALUES ($k, $c, 0, 0, $p)", ("$k", PathKey(fp)), ("$c", ci), ("$p", pct ?? 0.0));

                    var bms = new List<(string fp, string name, int ci, double? pct)>();
                    using (var cmd = Cmd("SELECT filepath, name, content_index, rel_pctg FROM epy.bookmarks"))
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read()) bms.Add((rd.GetString(0), rd.GetString(1), rd.GetInt32(2), Dbl(rd.GetValue(3))));
                    foreach (var (fp, name, ci, pct) in bms)
                        marks += ExecCount("INSERT OR IGNORE INTO bookmarks VALUES ($k, $n, $c, 0, 0, $p)", ("$k", PathKey(fp)), ("$n", name), ("$c", ci), ("$p", pct ?? 0.0));
                });
            }
            finally
            {
                Exec("DETACH DATABASE epy");
            }
        }

        var library_db = System.IO.Path.Combine(epyDir, "library.db");
        if (File.Exists(library_db))
        {
            Exec("ATTACH DATABASE $f AS epyl", ("$f", library_db));
            try
            {
                InTransaction(() =>
                {
                    folders += ExecCount("INSERT OR IGNORE INTO folders SELECT path FROM epyl.folders");
                    var rows = new List<(string path, string? t, string? a, string? added, int hidden, string? st, string? fin)>();
                    using (var cmd = Cmd("SELECT path, title, author, added, hidden, status, finished_at FROM epyl.books"))
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read())
                            rows.Add((rd.GetString(0), Str(rd.GetValue(1)), Str(rd.GetValue(2)), Str(rd.GetValue(3)), rd.IsDBNull(4) ? 0 : rd.GetInt32(4), Str(rd.GetValue(5)), Str(rd.GetValue(6))));
                    foreach (var r in rows)
                    {
                        UpsertBook(r.path, r.t, r.a);
                        Exec("""
                            UPDATE books SET added=COALESCE($ad, added), hidden=MAX(hidden, $h),
                                status=COALESCE(status, $s), finished_at=COALESCE(finished_at, $f) WHERE key=$k
                            """, ("$ad", r.added), ("$h", r.hidden), ("$s", r.st), ("$f", r.fin), ("$k", PathKey(r.path)));
                    }
                    // sessions only once: they have no natural key to merge on
                    if (Scalar<long>("SELECT COUNT(*) FROM sessions") == 0)
                        sessions += ExecCount("INSERT INTO sessions (key, started, seconds, progress_start, progress_end) SELECT key, started, seconds, progress_start, progress_end FROM epyl.sessions");
                });
            }
            finally
            {
                Exec("DETACH DATABASE epyl");
            }
        }
        SetMeta("epy_imported", Now());
        return $"Imported from {AppPaths.ShortPath(epyDir)}: {books} books, {states} positions, {marks} bookmarks, {sessions} sessions, {folders} folders";
    }
}
