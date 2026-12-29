using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Folio.Formats;

namespace Folio.Data;

/// <summary>What one computer knows about one book. Times are UTC.</summary>
public sealed class SyncEntry
{
    public string? Title { get; set; }
    /// <summary>The last time that the user moved in the book on this computer.</summary>
    public DateTime Time { get; set; }
    /// <summary>The user said no to a position of another computer. Do not ask again for this one or an older one.</summary>
    public DateTime Refused { get; set; }
    public int Chapter { get; set; }
    /// <summary>The position in the chapter. Rows depend on the settings of each computer.</summary>
    public double? Position { get; set; }
    public double? Progress { get; set; }
    public double? Total { get; set; }
    public string? Status { get; set; }
    public string? FinishedAt { get; set; }
}

public sealed class SyncFile
{
    public string? Computer { get; set; }
    public Dictionary<string, SyncEntry?>? Books { get; set; }
}

/// <summary>Another computer has a newer position. Here and There are texts such as "43 %" or "finished".</summary>
public sealed record SyncOffer(string Computer, string There, string Here, SyncEntry Entry);

/// <summary>
/// Progress in a folder that OneDrive, Syncthing or a similar program copies. Each computer writes only its own file,
/// so there are no conflicts, and reads the files of the others. A book is the same if its content is the same.
/// </summary>
public sealed partial class Library
{
    static readonly JsonSerializerOptions SyncJson = new() { WriteIndented = true, AllowTrailingCommas = true };
    readonly Dictionary<(string, long, DateTime), string> _ids = [];

    /// <summary>Empty: no sync.</summary>
    public string SyncFolder { get; set; } = "";
    /// <summary>Why the last sync failed, or null.</summary>
    public string? SyncError { get; private set; }

    /// <summary>Write the current progress of a book for the other computers.</summary>
    public void Publish(string key) => TrySync(key, (id, own, mine) =>
    {
        var entry = Current(key);
        entry.Refused = mine?.Refused ?? default;
        // a clock that is behind must not make the new position look old
        entry.Time = new[] { DateTime.UtcNow, (mine?.Time ?? default).AddSeconds(1), entry.Refused.AddSeconds(1) }.Max();
        Write(own, id, entry);
        return true;
    });

    /// <summary>The newest position of another computer, if the user has not seen it here.</summary>
    public SyncOffer? NewerPosition(string key) => TrySync(key, (id, own, mine) =>
    {
        var here = Current(key);
        if (mine == null)
        {
            // read here before the sync was on, or never; later, last_read also changes when the user only opens the book
            if (here.Progress != null) here.Time = ParseDt(Scalar<string>("SELECT last_read FROM books WHERE key=$k", ("$k", key)))?.ToUniversalTime() ?? default;
            Write(own, id, mine = here);
        }
        var known = mine.Time > mine.Refused ? mine.Time : mine.Refused;
        SyncOffer? newest = null;
        foreach (var path in Directory.GetFiles(ExpandHome(SyncFolder), "folio-*.json"))
        {
            if (path == own) continue;
            SyncFile? file;
            try { file = Read(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } // still on its way
            if (file?.Books?.GetValueOrDefault(id) is not { } there || there.Time <= known) continue;
            known = there.Time;
            newest = new(Regex.Replace(file.Computer ?? "?", @"\p{C}", ""), Place(there), Place(here), there);
        }
        return newest?.There == newest?.Here ? null : newest;
    });

    /// <summary>Continue at the position of the other computer.</summary>
    public void Accept(string key, SyncOffer offer) => TrySync(key, (id, own, mine) =>
    {
        var e = offer.Entry;
        static double? Part(double? value) => value is { } v ? Math.Clamp(v, 0, 1) : null;
        InTransaction(() =>
        {
            int width = GetReadingState(key)?.TextWidth ?? 0;
            Exec("DELETE FROM reading_states WHERE key=$k", ("$k", key));
            if (e.Progress != null)
                Exec("INSERT INTO reading_states VALUES ($k, $c, $w, 0, $p)", ("$k", key), ("$c", Math.Max(0, e.Chapter)), ("$w", width), ("$p", Part(e.Position) ?? 0));
            Exec("UPDATE books SET progress=$p, total=$t, status=$s, finished_at=$f WHERE key=$k", ("$k", key), ("$p", Part(e.Progress)), ("$t", Part(e.Total)),
                ("$s", e.Status is Status.Reading or Status.Unread or Status.Finished ? e.Status : null), ("$f", ParseDt(e.FinishedAt) is { } f ? Iso(f) : null));
        });
        var entry = Current(key);
        entry.Time = e.Time;
        Write(own, id, entry);
        return true;
    });

    public void Refuse(string key, SyncOffer offer) => TrySync(key, (id, own, mine) =>
    {
        mine ??= Current(key);
        mine.Refused = offer.Entry.Time;
        Write(own, id, mine);
        return true;
    });

    T? TrySync<T>(string key, Func<string, string, SyncEntry?, T?> action)
    {
        SyncError = null;
        if (string.IsNullOrWhiteSpace(SyncFolder)) return default;
        try
        {
            var folder = ExpandHome(SyncFolder);
            if (!Directory.Exists(folder)) throw new IOException($"the folder {folder} does not exist"); // a typing error, or a drive that is not there
            if (ContentId(key) is not { } id) return default;
            if (GetMeta("sync_id") is not { } computer) SetMeta("sync_id", computer = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant());
            var own = System.IO.Path.Combine(folder, $"folio-{computer}.json");
            return action(id, own, File.Exists(own) ? Read(own)?.Books?.GetValueOrDefault(id) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SyncError = "Sync: " + e.Message.ReplaceLineEndings(" ");
            return default;
        }
    }

    /// <summary>The same for the same file on each computer. Null if the file is not there.</summary>
    string? ContentId(string key)
    {
        if (Scalar<string>("SELECT path FROM books WHERE key=$k", ("$k", key)) is not { } path) return null;
        if (Ebooks.IsUrl(path)) return path;
        var file = new FileInfo(path);
        if (!file.Exists) return null;
        var now = (key, file.Length, file.LastWriteTimeUtc);
        if (_ids.TryGetValue(now, out var id)) return id;
        using var data = file.OpenRead();
        return _ids[now] = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    SyncEntry Current(string key)
    {
        var state = GetReadingState(key);
        using var rd = _db.Query("SELECT title, progress, total, status, finished_at FROM books WHERE key=$k", ("$k", key));
        if (!rd.Read()) return new();
        return new()
        {
            Title = Str(rd.GetValue(0)), Progress = Dbl(rd.GetValue(1)), Total = Dbl(rd.GetValue(2)), Status = Str(rd.GetValue(3)), FinishedAt = Str(rd.GetValue(4)),
            Chapter = state?.Chapter ?? 0, Position = state?.RelPctg,
        };
    }

    /// <summary>Where the book opens: at its total, see ReaderView.Run.</summary>
    string Place(SyncEntry e)
    {
        if (e.Status is Status.Finished or Status.Unread) return e.Status;
        double total = Math.Max(e.Total ?? 0, e.Progress ?? 0);
        return e.Status == null && total >= FinishedThreshold ? Status.Finished
            : ((total < FinishedThreshold ? total : e.Progress ?? 0) * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %";
    }

    /// <summary>Null if the file is damaged, for example half copied.</summary>
    static SyncFile? Read(string path)
    {
        try { return JsonSerializer.Deserialize<SyncFile>(File.ReadAllText(path), SyncJson); }
        catch (JsonException) { return null; }
    }

    static void Write(string own, string id, SyncEntry entry)
    {
        var file = (File.Exists(own) ? Read(own) : null) ?? new();
        file.Computer = Environment.MachineName;
        (file.Books ??= [])[id] = entry;
        var part = own + ".part";
        File.WriteAllText(part, JsonSerializer.Serialize(file, SyncJson));
        File.Move(part, own, overwrite: true); // the sync program never sees half a file
    }
}
