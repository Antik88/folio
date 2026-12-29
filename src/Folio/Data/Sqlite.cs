using System.Runtime.InteropServices;
using System.Text;

namespace Folio.Data;

/// <param name="Code">The primary result code of SQLite, for example 19 for a constraint.</param>
public sealed class SqliteException(int code, string message) : Exception(message)
{
    public int Code { get; } = code & 0xFF;
}

/// <summary>
/// A connection to SQLite, with only what <see cref="Library"/> needs. SQLite comes from the operating system, so the package does not carry it.
/// The one in Windows has no 'localtime' (it gives NULL): use <see cref="Library.Now"/> in SQL parameters.
/// </summary>
public sealed class Sqlite : IDisposable
{
    const int Row = 100, Done = 101, ReadWriteCreate = 6, Null = 5;
    IntPtr _db;

    static Sqlite() => NativeLibrary.SetDllImportResolver(typeof(Sqlite).Assembly, (name, _, _) =>
        name != "sqlite3" ? 0 : NativeLibrary.Load(
            OperatingSystem.IsWindows() ? "winsqlite3.dll"
            : OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib"
            : "libsqlite3.so.0"));

    public Sqlite(string file)
    {
        Check(sqlite3_open_v2(Utf8(file), out _db, ReadWriteCreate, 0));
        SetTimeout(30);
    }

    public void Dispose()
    {
        sqlite3_close_v2(_db);
        _db = 0;
    }

    /// <summary>How long to wait while another program writes.</summary>
    public void SetTimeout(int seconds) => sqlite3_busy_timeout(_db, seconds * 1000);

    /// <summary>Runs one or more statements. Returns how many rows the last INSERT, UPDATE or DELETE changed.</summary>
    public int Exec(string sql, params (string, object?)[] args)
    {
        var text = Marshal.StringToCoTaskMemUTF8(sql);
        try
        {
            for (var next = text; Marshal.ReadByte(next) != 0;)
            {
                using var rows = Prepare(next, args, out next);
                while (rows.Read()) { }
            }
            return sqlite3_changes(_db);
        }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    /// <summary>The rows of one SELECT.</summary>
    public Rows Query(string sql, params (string, object?)[] args)
    {
        var text = Marshal.StringToCoTaskMemUTF8(sql);
        try { return Prepare(text, args, out _); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    Rows Prepare(IntPtr sql, (string Name, object? Value)[] args, out IntPtr next)
    {
        Check(sqlite3_prepare_v2(_db, sql, -1, out var statement, out next));
        var rows = new Rows(this, statement); // the statement is 0 for a space or a comment, and SQLite accepts that
        try
        {
            for (int i = 1, n = sqlite3_bind_parameter_count(statement); i <= n; i++)
            {
                var name = Marshal.PtrToStringUTF8(sqlite3_bind_parameter_name(statement, i));
                var value = args.First(a => a.Name == name).Value;
                Check(value switch
                {
                    null => sqlite3_bind_null(statement, i),
                    string s => sqlite3_bind_text(statement, i, Utf8(s), Encoding.UTF8.GetByteCount(s), -1), // -1: SQLite makes a copy
                    double d => sqlite3_bind_double(statement, i, d),
                    int or long => sqlite3_bind_int64(statement, i, Convert.ToInt64(value)),
                    _ => throw new ArgumentException($"{name} has the type {value.GetType()}"),
                });
            }
            return rows;
        }
        catch
        {
            rows.Dispose();
            throw;
        }
    }

    void Check(int result)
    {
        if (result is not (0 or Row or Done)) throw new SqliteException(result, $"SQLite error {result}: {Marshal.PtrToStringUTF8(sqlite3_errmsg(_db))}");
    }

    static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + '\0');

    public sealed class Rows(Sqlite db, IntPtr statement) : IDisposable
    {
        public void Dispose()
        {
            sqlite3_finalize(statement);
            statement = 0;
        }

        public bool Read()
        {
            if (statement == 0) return false;
            int result = sqlite3_step(statement);
            db.Check(result);
            return result == Row;
        }

        public bool IsNull(int column) => sqlite3_column_type(statement, column) == Null;

        public long GetInt64(int column) => sqlite3_column_int64(statement, NotNull(column));
        public int GetInt32(int column) => checked((int)GetInt64(column));
        public double GetDouble(int column) => sqlite3_column_double(statement, NotNull(column));
        public string GetString(int column)
        {
            var text = sqlite3_column_text(statement, NotNull(column));
            return Marshal.PtrToStringUTF8(text, sqlite3_column_bytes(statement, column));
        }

        /// <summary>A long, a double, a string or null.</summary>
        public object? GetValue(int column) => sqlite3_column_type(statement, column) switch
        {
            1 => GetInt64(column),
            2 => GetDouble(column),
            Null => null,
            _ => GetString(column),
        };

        int NotNull(int column) => IsNull(column) ? throw new InvalidOperationException($"Column {column} is NULL") : column;
    }

    [DllImport("sqlite3")] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("sqlite3")] static extern int sqlite3_close_v2(IntPtr db);
    [DllImport("sqlite3")] static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
    [DllImport("sqlite3")] static extern int sqlite3_changes(IntPtr db);
    [DllImport("sqlite3")] static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport("sqlite3")] static extern int sqlite3_prepare_v2(IntPtr db, IntPtr sql, int bytes, out IntPtr statement, out IntPtr next);
    [DllImport("sqlite3")] static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("sqlite3")] static extern int sqlite3_step(IntPtr statement);
    [DllImport("sqlite3")] static extern int sqlite3_bind_parameter_count(IntPtr statement);
    [DllImport("sqlite3")] static extern IntPtr sqlite3_bind_parameter_name(IntPtr statement, int index);
    [DllImport("sqlite3")] static extern int sqlite3_bind_null(IntPtr statement, int index);
    [DllImport("sqlite3")] static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
    [DllImport("sqlite3")] static extern int sqlite3_bind_double(IntPtr statement, int index, double value);
    [DllImport("sqlite3")] static extern int sqlite3_bind_text(IntPtr statement, int index, byte[] value, int bytes, IntPtr destructor);
    [DllImport("sqlite3")] static extern int sqlite3_column_type(IntPtr statement, int column);
    [DllImport("sqlite3")] static extern long sqlite3_column_int64(IntPtr statement, int column);
    [DllImport("sqlite3")] static extern double sqlite3_column_double(IntPtr statement, int column);
    [DllImport("sqlite3")] static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport("sqlite3")] static extern int sqlite3_column_bytes(IntPtr statement, int column);
}
