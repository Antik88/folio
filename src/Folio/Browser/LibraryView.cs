using System.Globalization;
using Folio.Data;
using Folio.Formats;
using Folio.Text;
using Folio.Tui;
using Lib = Folio.Data.Library;

namespace Folio.Browser;

public static class Fmt
{
    static readonly CultureInfo En = CultureInfo.InvariantCulture;

    public static string Dur(double? seconds)
    {
        if (seconds is null or 0) return "—";
        if (seconds < 60) return "<1m";
        int mins = (int)(seconds.Value / 60);
        int h = mins / 60, m = mins % 60;
        return h > 0 ? $"{h}h {m:00}m" : $"{m}m";
    }

    public static string When(DateTime? dt)
    {
        if (dt is not { } d) return "never";
        var now = DateTime.Now;
        int days = (now.Date - d.Date).Days;
        if (days == 0) return d.ToString("HH:mm", En);
        if (days == 1) return "yesterday";
        if (days < 7) return $"{days}d ago";
        if (d.Year == now.Year) return d.ToString("MMM dd", En);
        return d.ToString("MMM yyyy", En);
    }

    public static string Pct(double? p) => p is { } v ? $"{(int)(v * 100),3}%" : "  — ";

    public static string Bar(double? p, int width)
    {
        int filled = Math.Clamp((int)Math.Round((p ?? 0) * width), 0, width);
        return new string('█', filled) + new string('░', width - filled);
    }

    public static string Size(long n)
    {
        double size = n;
        foreach (var unit in new[] { "B", "KB", "MB", "GB" })
        {
            if (size < 1024 || unit == "GB")
                return unit == "B" ? $"{size:0} {unit}" : string.Format(En, "{0:0.0} {1}", size, unit);
            size /= 1024;
        }
        return $"{n} B";
    }
}

/// <summary>The library browser (a port of epyl's curses UI), vim-style keys.</summary>
public sealed class LibraryView
{
    internal static readonly string[] Filters = ["all", Status.Reading, Status.Unread, Status.Finished];
    internal static readonly string[] Sorts = ["recent", "title", "author", "progress", "added"];
    static readonly Dictionary<string, string> Glyph = new()
    {
        [Status.Reading] = "●", [Status.Unread] = "○", [Status.Finished] = "✓",
    };

    /// <summary>The help: a title without an action starts a group.</summary>
    static readonly (string Action, string Text)[] Help =
    [
        ("", "Movement (takes a count: 5j)"),
        ("Down", "down"), ("Up", "up"), ("Top", "first book (12gg goes to book 12)"), ("Bottom", "last book"),
        ("HalfPageDown", "half a page down"), ("HalfPageUp", "half a page up"), ("PageDown", "page down"), ("PageUp", "page up"),
        ("ScreenTop", "top of the screen"), ("ScreenMiddle", "middle of the screen"), ("ScreenBottom", "bottom of the screen"),
        ("", "Opening"),
        ("Open", "read the book"),
        ("", "Search & view"),
        ("Search", "search (title, author, tags, file name), live as you type"), ("NextMatch", "next match"), ("PrevMatch", "previous match"),
        ("ClearSearch", "clear search and count, then the tag"),
        ("Filter", "filter: all → reading → unread → finished"), ("PrevFilter", "the same filters backwards"),
        ("Sort", "cycle sort order"), ("ReverseSort", "reverse sort order"),
        ("Details", "toggle the details panel"), ("Covers", "toggle book covers in the details panel"),
        ("Tracker", "reading tracker (goal, streak, calendar, totals)"), ("Settings", "settings: see and change every value of the settings files"),
        ("", "Tracking"),
        ("ToggleFinished", "toggle finished"), ("MarkUnread", "mark unread"), ("ResetTotal", "set the total back to the current position"),
        ("ResetProgress", "reset progress (asks first; bookmarks and sessions stay)"),
        ("Remove", "remove from list (progress kept)"), ("Undo", "undo the removal"),
        ("Delete", "delete the book: file, progress and bookmarks (asks first)"),
        ("EditTags", "your own tags, with commas between them"),
        ("", "Library"),
        ("AddFolder", "add a folder to watch (scanned recursively)"), ("Catalog", "find and download free books online"), ("Rescan", "rescan watched folders"),
        ("Command", "commands, see below"), ("Redraw", "draw the screen again"), ("Help", "this help"), ("Quit", "quit"),
    ];

    const string HelpEnd = """

         Commands
           :q  :add DIR  :rmdir DIR  :folders  :rescan  :sort NAME  :filter NAME  :N (go to book N)
           :tag NAME (only books with this tag; Esc shows all)  :tag (list of all tags)
           :catalog WORDS (search Project Gutenberg)  :catalog URL (another OPDS catalog, such as Calibre)
           :import (bring over epy's progress again)
           :export FILE (all reading sessions as CSV)  :settings

         You can change every key in the settings (keys.json).
         Keys follow the physical keyboard, so they work with a Russian or Belarusian layout too.
         Settings: config.json, reader.json, theme.json, keys.json, tracker.json (folio --config).
        """;

    readonly Terminal _term;
    readonly Screen _scr;
    readonly Lib _lib;
    readonly Config _cfg;
    Settings _set => _cfg.Setting;
    LibraryTheme _theme => _cfg.Theme.Library;
    TrackerConfig _goals => _cfg.Tracker;
    Keymap _keys = null!, _windowKeys = null!, _promptKeys = null!;
    Tracker _tracker = null!;
    List<Book> _books = new();
    List<Book> _view = new();
    string _filter = "all", _sort = "recent";
    bool _reverse;
    int _cursor, _top;
    string? _query, _tag;
    bool _queryBackward;
    bool _showInfo = true, _infoFull;
    string _count = "";
    readonly Stack<string> _undo = new();
    public string Message = "";

    readonly CoverStore? _store;
    readonly string _coversWhy = "";
    bool _showCovers;

    Style Accent => new(_theme.Accent.Value);
    Style Done => new(_theme.Finished.Value);
    Style ReadingC => new(_theme.Reading.Value);
    Style Missing => new(_theme.Missing.Value);
    Style Muted => new(_theme.Muted.Value);
    Style Header => new(_theme.HeaderForeground.Value, _theme.HeaderBackground.Value, Attr.Bold);

    public LibraryView(Terminal term, Screen scr, Lib lib, Config cfg, string? selectKey = null)
    {
        _term = term;
        _scr = scr;
        _lib = lib;
        _cfg = cfg;
        var env = Environment.GetEnvironmentVariable("FOLIO_COVERS");
        bool coversOff = env is "0" or "off" or "no" or "false";
        if (coversOff) _coversWhy = "Covers are off (FOLIO_COVERS=0)";
        else
        {
            try { _store = new CoverStore(AppPaths.Covers); }
            catch (IOException e) { _coversWhy = "Cover cache unavailable: " + e.Message; }
        }
        TakeSettings();
        Reload(selectKey);
    }

    void TakeSettings()
    {
        _keys = _cfg.LibraryKeys;
        _windowKeys = _cfg.WindowKeys;
        _promptKeys = _cfg.PromptKeys;
        if (Filters.Contains(_set.LibraryFilter)) _filter = _set.LibraryFilter;
        if (Sorts.Contains(_set.LibrarySort)) _sort = _set.LibrarySort;
        _reverse = _set.LibraryReverseSort;
        _showInfo = _set.ShowDetails;
        _showCovers = _store != null && _set.Covers;
    }

    void OpenSettings()
    {
        try { _cfg.Reload(); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Message = e.Message;
            return;
        }
        new SettingsView(_term, _scr, _cfg).Run();
        Program.Apply(_cfg, _lib, _scr);
        TakeSettings();
        Reload();
    }

    Book? Current => _cursor >= 0 && _cursor < _view.Count ? _view[_cursor] : null;

    void Remember(string setting, System.Text.Json.Nodes.JsonNode value) => _cfg.Remember(Config.MainFile, setting, value);

    void SetFilter(string filter)
    {
        Remember(nameof(Settings.LibraryFilter), _filter = filter);
        RebuildView();
    }

    void SetSort(string sort)
    {
        Remember(nameof(Settings.LibrarySort), _sort = sort);
        RebuildView();
    }

    // ------------------------------------------------------------------ data
    public void Reload(string? selectKey = null)
    {
        var keep = selectKey ?? Current?.Key;
        _books = _lib.Books();
        _tracker = TrackerView.Load(_lib, _goals);
        RebuildView(keep);
    }

    void RebuildView(string? keep = null)
    {
        keep ??= Current?.Key;
        IEnumerable<Book> items = _books.Where(b => (_filter == "all" || b.Status == _filter) && (_tag == null || HasTag(b, _tag)));
        var min = DateTime.MinValue;
        items = _sort switch
        {
            "title" => items.OrderBy(b => b.DisplayTitle, StringComparer.CurrentCultureIgnoreCase),
            "author" => items.OrderBy(b => b.Author ?? "\uffff", StringComparer.CurrentCultureIgnoreCase).ThenBy(b => b.DisplayTitle, StringComparer.CurrentCultureIgnoreCase),
            "progress" => items.OrderByDescending(b => b.Total ?? 0),
            "added" => items.OrderByDescending(b => b.Added ?? min),
            _ => items.OrderByDescending(b => b.LastRead ?? min).ThenByDescending(b => b.Added ?? min),
        };
        _view = items.ToList();
        if (_reverse) _view.Reverse();
        _cursor = 0;
        if (keep != null)
        {
            int i = _view.FindIndex(b => b.Key == keep);
            if (i >= 0) _cursor = i;
        }
        Clamp();
    }

    public void Rescan()
    {
        if (_lib.Folders().Count == 0)
        {
            Message = $"No watched folders yet: press {_keys.First("AddFolder")} to add one";
            return;
        }
        var targets = _lib.ScanTargets();
        var todo = targets.Where(_lib.NeedsMetadata).ToList();
        for (int i = 0; i < todo.Count; i++)
        {
            Flash($"Scanning {i + 1}/{todo.Count}: {Path.GetFileName(todo[i])}");
            var (title, author, tags) = Ebooks.ReadMetadata(todo[i]);
            _lib.UpsertBook(todo[i], title, author, tags: tags);
        }
        Reload();
        Message = $"Scanned {targets.Count} file(s), {todo.Count} new or changed";
    }

    // -------------------------------------------------------------- geometry
    int ListRows => Math.Max(1, _scr.Rows - 3);
    int InfoWidth => _showInfo && _scr.Cols >= 90 ? Math.Clamp(_set.DetailsWidth, 20, _scr.Cols - 48) : 0;

    void Clamp()
    {
        int n = _view.Count;
        _cursor = n > 0 ? Math.Clamp(_cursor, 0, n - 1) : 0;
        int rows = ListRows;
        if (_cursor < _top) _top = _cursor;
        else if (_cursor >= _top + rows) _top = _cursor - rows + 1;
        _top = Math.Clamp(_top, 0, Math.Max(0, n - rows));
    }

    // --------------------------------------------------------------- drawing
    void Put(int y, int x, string s, Style st = default)
    {
        if (y < 0 || y >= _scr.Rows || x >= _scr.Cols) return;
        _scr.Put(y, x, TextWidth.Fit(s, _scr.Cols - x, pad: false), st);
    }

    void Flash(string text)
    {
        Put(_scr.Rows - 1, 0, TextWidth.Fit(text, _scr.Cols - 1), Accent);
        _scr.Flush();
    }

    public void Draw(bool flush = true)
    {
        _scr.Resize();
        _scr.Base = new Style(_theme.Foreground.Value, _theme.Background.Value);
        _scr.Clear();
        int rows = _scr.Rows, cols = _scr.Cols;
        if (rows < 6 || cols < 40)
        {
            Put(0, 0, "Terminal too small");
            if (flush) _scr.Flush();
            return;
        }

        int reading = _books.Count(b => b.Status == Status.Reading);
        int done = _books.Count(b => b.Status == Status.Finished);
        double total = _books.Sum(b => b.TimeSpent);
        string left = $" folio  {_books.Count} books · {reading} reading · {done} finished · {Fmt.Dur(total)} read · today {TrackerView.Today(_tracker)}{(_tracker.Streak is > 0 and var st ? $" · streak {st}d" : "")}";
        string right = $"{(_tag != null ? $"#{_tag} · " : "")}{_filter} · {_sort}{(_reverse ? " ↑" : "")} ";
        Put(0, 0, TextWidth.Fit(left, cols - TextWidth.Of(right)) + right, Header);

        int iw = InfoWidth;
        if (_infoFull && cols < 90) DrawInfo(1, 0, cols);
        else
        {
            int lw = cols - iw - (iw > 0 ? 1 : 0);
            DrawList(1, lw);
            if (iw > 0)
            {
                for (int y = 1; y < rows - 1; y++) Put(y, lw, "│", Muted);
                DrawInfo(1, lw + 2, iw - 1);
            }
        }
        DrawFooter();
        if (flush) _scr.Flush();

        // warm up the neighbours so j/k feels instant
        if (_store != null && _showCovers)
            foreach (int i in new[] { _cursor + 1, _cursor - 1, _cursor + 2 })
                if (i >= 0 && i < _view.Count && _view[i].Exists && !Ebooks.IsUrl(_view[i].Path))
                    _store.Prefetch(_view[i].Key, _view[i].Path);
    }

    void DrawList(int y0, int width)
    {
        bool wide = width >= 72;
        int rightW = (wide ? 13 : 0) + 4 + 2 + 9;
        Put(y0, 0, TextWidth.Fit($"   {_view.Count} shown", width - rightW) + TextWidth.Fit(wide ? "PROGRESS" : "", wide ? 13 : 0) + "   %  LAST READ", Muted);
        if (_view.Count == 0)
        {
            var hint = _books.Count > 0 ? "No books match this filter." : $"Library is empty: press {_keys.First("AddFolder")} to add a folder, or open a book with folio PATH.";
            Put(y0 + 2, 3, hint, Muted);
            return;
        }
        var q = _query?.ToLowerInvariant() ?? "";
        for (int row = 0; row < ListRows; row++)
        {
            int i = _top + row;
            if (i >= _view.Count) break;
            var b = _view[i];
            int y = y0 + 1 + row;
            bool sel = i == _cursor;
            Style S(Style s) => sel ? s.Over(_theme.Selection) : s;

            string status = b.Status;
            string glyph;
            Style gst;
            if (!b.Exists) { glyph = "✗"; gst = Missing; }
            else
            {
                glyph = Glyph[status];
                gst = status == Status.Finished ? Done : status == Status.Reading ? ReadingC : Muted;
            }

            string title = b.DisplayTitle;
            string author = b.Author != null ? $" — {b.Author}" : "";
            int midW = width - 3 - rightW - 1;
            string t = TextWidth.Fit(title, midW, pad: false);
            string a = TextWidth.Fit(author, midW - TextWidth.Of(t), pad: false);
            string filler = new(' ', Math.Max(0, midW - TextWidth.Of(t) - TextWidth.Of(a)));
            bool matched = q.Length > 0 && Matches(b, q);
            Style tst = new Style(Attr: Attr.Bold);
            if (matched && !sel) tst = ReadingC.With(Attr.Bold);
            if (!b.Exists) tst = Missing;

            Put(y, 0, new string(' ', width), S(default));
            Put(y, 1, glyph, S(gst));
            Put(y, 3, t, S(tst));
            Put(y, 3 + TextWidth.Of(t), a + filler, S(sel ? default : Muted));
            int x = 3 + midW + 1;
            if (wide)
            {
                Put(y, x, Fmt.Bar(b.Total, 12), S(status == Status.Finished ? Done : Accent));
                x += 13;
            }
            Put(y, x, Fmt.Pct(b.Total), S(default));
            Put(y, x + 6, TextWidth.Fit(Fmt.When(b.LastRead), 9), S(sel ? default : Muted));
        }
    }

    List<(string text, Style st)> InfoLines(int width)
    {
        var b = Current;
        var outl = new List<(string, Style)>();
        if (b == null) return [("Nothing selected", Muted)];
        foreach (var l in TextWidth.Wrap(b.DisplayTitle, width).DefaultIfEmpty("")) outl.Add((l, new Style(Attr: Attr.Bold)));
        if (b.Author != null) foreach (var l in TextWidth.Wrap(b.Author, width)) outl.Add((l, Accent));
        foreach (var l in TextWidth.Wrap(string.Join(", ", b.Tags), width)) outl.Add((l, Muted));
        outl.Add(("", default));

        string status = b.Exists ? b.Status : "file missing";
        var sst = status == Status.Finished ? Done : status == Status.Reading ? ReadingC : b.Exists ? Muted : Missing;
        outl.Add(($"{Glyph.GetValueOrDefault(status, "✗")} {status}", sst.With(Attr.Bold)));
        int bw = Math.Max(10, width - 6);
        outl.Add(($"{Fmt.Bar(b.Total, bw)} {Fmt.Pct(b.Total).Trim()}", status == Status.Finished ? Done : Accent));
        outl.Add(("", default));

        void Kv(string k, string v) => outl.Add(($"{k,-13}{v}", default));
        if (b.Progress != null) Kv("Now at", Fmt.Pct(b.Progress).Trim());
        Kv("Last read", b.LastRead != null ? Fmt.When(b.LastRead) : "never");
        Kv("Added", b.Added?.ToString("yyyy-MM-dd") ?? "—");
        if (b.FinishedAt != null) Kv("Finished", b.FinishedAt.Value.ToString("yyyy-MM-dd"));
        Kv("Time read", Fmt.Dur(b.TimeSpent));
        Kv("Sessions", b.Sessions > 0 ? b.Sessions.ToString() : "—");
        if (b.Sessions > 0) Kv("Avg session", Fmt.Dur(b.TimeSpent / b.Sessions));
        if (b.EtaSeconds is { } eta) Kv("Time left", "~" + Fmt.Dur(eta));
        Kv("Format", b.Size > 0 ? $"{b.Format}  {Fmt.Size(b.Size)}" : b.Format);
        outl.Add(("", default));
        foreach (var l in TextWidth.Wrap(AppPaths.ShortPath(b.Path).Replace(' ', '\u00A0'), width)) outl.Add((l.Replace('\u00A0', ' '), Muted));

        var sessions = _lib.SessionsFor(b.Key, 6);
        if (sessions.Count > 0)
        {
            outl.Add(("", default));
            outl.Add(("Recent sessions", new Style(Attr: Attr.Bold)));
            foreach (var s in sessions)
            {
                string when = s.Started.ToString("MMM dd HH:mm", CultureInfo.InvariantCulture);
                string delta = "";
                if (s.ProgressStart != null && s.ProgressEnd != null) delta = $"{(s.ProgressEnd - s.ProgressStart) * 100:+0;-0;+0}%";
                else if (s.ProgressEnd != null) delta = $"→{s.ProgressEnd * 100:0}%";
                outl.Add(($"{when}  {Fmt.Dur(s.Seconds),7}  {delta,5}", Muted));
            }
        }
        return outl;
    }

    (int w, int h)? CoverSize(int availRows, int width)
    {
        if (!_showCovers || _store == null) return null;
        int h = Math.Min(_set.CoverHeight, availRows - 14);
        if (h < 6) return null;
        int w = Math.Min(width - 1, (int)Math.Round(h * 4 / 3.0));
        return w >= 6 ? (w, h) : null;
    }

    void DrawInfo(int y0, int x0, int width)
    {
        int rows = _scr.Rows;
        var b = Current;
        if (b != null && CoverSize(rows - 1 - y0, width) is var (w, h))
        {
            int cx = x0 + (width - w) / 2;
            object state = b.Exists && !Ebooks.IsUrl(b.Path) ? _store!.Get(b.Key, b.Path) : CoverStore.None;
            if (state is RgbImage img) CoverArt.DrawImage(_scr, y0, cx, w, h, img, b.Key);
            else CoverArt.DrawPlaceholder(_scr, y0, cx, w, h, b.DisplayTitle, b.Author);
            y0 += h + 1;
        }
        var lines = InfoLines(width);
        for (int i = 0; i < lines.Count && y0 + i < rows - 1; i++)
            Put(y0 + i, x0, TextWidth.Fit(lines[i].text, width, pad: false), lines[i].st);
    }

    void DrawFooter()
    {
        int rows = _scr.Rows, cols = _scr.Cols;
        string text;
        Style st;
        if (Message.Length > 0) { text = Message; st = Accent; }
        else
        {
            string pend = _count + _keys.Pending;
            string F(string action) => _keys.First(action);
            text = $"{F("Down")}/{F("Up")} move · {F("Open")} open · {F("Search")} search · {F("Filter")} filter · {F("Sort")} sort · {F("ToggleFinished")} finished · {F("Details")} info · {F("Help")} help · {F("Quit")} quit";
            if (pend.Length > 0) text = TextWidth.Fit(text, cols - pend.Length - 2) + "  " + pend;
            st = Muted;
        }
        Put(rows - 1, 0, TextWidth.Fit(text, cols - 1), st);
    }

    /// <summary>Full-screen scrollable text; the movement keys scroll, any other key closes.</summary>
    void Popup(string title, IReadOnlyList<string> lines, bool center = false)
    {
        int top = 0, width = lines.Max(TextWidth.Of);
        while (true)
        {
            _scr.Resize();
            _scr.Clear();
            int rows = _scr.Rows, cols = _scr.Cols;
            Put(0, 0, TextWidth.Fit($" {title}", cols), Header);
            int body = rows - 2;
            int x = center ? Math.Max(1, (cols - width) / 2) : 1, y = center ? Math.Max(1, 1 + (body - lines.Count) / 2) : 1;
            for (int i = 0; i < body && top + i < lines.Count; i++) Put(y + i, x, TextWidth.Fit(lines[top + i], cols - x - 1, pad: false));
            Put(rows - 1, 0, TextWidth.Fit($" {_keys.First("Down")}/{_keys.First("Up")} scroll · {_keys.First("Quit")} close", cols - 1), Muted);
            _scr.Flush();
            var k = _keys.Feed(_term.ReadKey());
            int maxTop = Math.Max(0, lines.Count - body);
            switch (_keys.ActionOf(k))
            {
                case "Down": top = Math.Min(maxTop, top + 1); break;
                case "Up": top = Math.Max(0, top - 1); break;
                case "HalfPageDown" or "PageDown": top = Math.Min(maxTop, top + body / 2); break;
                case "HalfPageUp" or "PageUp": top = Math.Max(0, top - body / 2); break;
                case "Bottom": top = maxTop; break;
                case "Top": top = 0; break;
                default:
                    if (k == Key.Resize || k == Key.None) break;
                    return;
            }
        }
    }

    List<string> HelpLines()
    {
        int w = Help.Max(h => TextWidth.Of(_keys.KeysOf(h.Action))) + 2;
        var lines = new List<string>();
        foreach (var (action, text) in Help)
            if (action.Length > 0) lines.Add("   " + TextWidth.Fit(_keys.KeysOf(action), w) + text);
            else lines.AddRange(lines.Count > 0 ? ["", " " + text] : [" " + text]);
        lines.AddRange(HelpEnd.ReplaceLineEndings("\n").Split('\n'));
        return lines;
    }

    // ----------------------------------------------------------------- input
    Key GetKey(bool wake = false)
    {
        if (!wake || _store == null) return _term.ReadKey();
        return _term.ReadKey(wake: () => _store.Poll());
    }

    string? Ask(string prefix, string initial = "", Action<string>? onChange = null, bool backspaceCancels = true) =>
        Prompt.Read(_term, _scr, _promptKeys, prefix, () => Draw(flush: false), initial, onChange, backspaceCancels: backspaceCancels);

    bool Confirm(string question)
    {
        Draw(flush: false);
        Put(_scr.Rows - 1, 0, TextWidth.Fit(question + $" ({_windowKeys.First("Yes")} = yes) ", _scr.Cols - 1), ReadingC.With(Attr.Bold));
        _scr.Flush();
        return _windowKeys.Is("Yes", GetKey());
    }

    // ----------------------------------------------------------------- search
    static bool Matches(Book b, string q) =>
        $"{b.DisplayTitle}\n{b.Author}\n{b.FileName}\n{string.Join('\n', b.Tags)}".Contains(q, StringComparison.OrdinalIgnoreCase);

    static bool HasTag(Book b, string tag) => b.Tags.Any(t => t.Contains(tag, StringComparison.CurrentCultureIgnoreCase));

    bool Search(bool forward, int? start = null, bool skipCurrent = true)
    {
        if (string.IsNullOrEmpty(_query) || _view.Count == 0) return false;
        int n = _view.Count, origin = start ?? _cursor, step = forward ? 1 : -1, first = skipCurrent ? step : 0;
        for (int off = 0; off < n; off++)
        {
            int i = (((origin + first + step * off) % n) + n) % n;
            if (!Matches(_view[i], _query)) continue;
            bool wrapped = (forward && i < origin) || (!forward && i > origin);
            _cursor = i;
            Clamp();
            Message = wrapped ? (forward ? "search hit BOTTOM, continuing at TOP" : "search hit TOP, continuing at BOTTOM") : "";
            return true;
        }
        Message = $"Pattern not found: {_query}";
        return false;
    }

    void StartSearch(bool backward)
    {
        int origin = _cursor;
        var old = _query;
        void Live(string text)
        {
            _query = text.Length > 0 ? text : null;
            _cursor = origin;
            if (text.Length > 0)
            {
                Search(!backward, origin, skipCurrent: false);
                Message = "";
            }
            Clamp();
        }
        var result = Ask(backward ? "?" : "/", onChange: Live);
        if (result == null)
        {
            _query = old;
            _cursor = origin;
            Clamp();
            Message = "";
        }
        else if (result.Length == 0)
        {
            // empty pattern repeats the previous search, like vim
            _query = old;
            _queryBackward = backward;
            if (old != null) Search(!backward, origin);
        }
        else
        {
            _query = result;
            _queryBackward = backward;
            if (!Search(!backward, origin, skipCurrent: false))
            {
                _cursor = origin;
                Clamp();
            }
        }
    }

    // ---------------------------------------------------------------- commands
    /// <summary>Returns true to quit.</summary>
    bool Command(string line)
    {
        var parts = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        string cmd = parts[0], arg = parts.Length > 1 ? parts[1].Trim().Trim('"') : "";
        switch (cmd)
        {
            case "q" or "q!" or "qa" or "quit" or "x" or "wq":
                return true;
            case var d when int.TryParse(d, out int nb):
                _cursor = nb - 1;
                Clamp();
                break;
            case "add" or "a":
                AddFolder(arg.Length > 0 ? arg : Environment.CurrentDirectory);
                break;
            case "rmdir" or "rmfolder":
            {
                var f = arg.Length > 0 ? arg : Environment.CurrentDirectory;
                Message = _lib.RemoveFolder(f) ? $"Stopped watching {f} (its books stay listed)" : $"Not a watched folder: {f}";
                break;
            }
            case "folders" or "dirs":
            {
                var folders = _lib.Folders();
                Popup("Watched folders", folders.Count > 0 ? folders : ["(none) — add one with :add DIR or a"]);
                break;
            }
            case "rescan" or "scan":
                Rescan();
                break;
            case "sort" when Sorts.Contains(arg):
                SetSort(arg);
                break;
            case "filter" when Filters.Contains(arg):
                SetFilter(arg);
                break;
            case "tag" or "tags" when arg.Length == 0:
            {
                var tags = _books.SelectMany(b => b.Tags).GroupBy(t => t, StringComparer.CurrentCultureIgnoreCase)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(g => $"{g.Count(),4}  {g.Key}").ToList();
                Popup("Tags", tags.Count > 0 ? tags : [$"(none) — press {_keys.First("EditTags")} on a book to add your own"]);
                break;
            }
            case "tag" or "tags":
                arg = arg.TrimStart('#');
                if (!_books.Any(b => HasTag(b, arg))) Message = $"No book has the tag {arg}";
                else
                {
                    _tag = arg;
                    RebuildView();
                }
                break;
            case "catalog":
                OpenCatalog(arg);
                break;
            case "help" or "h":
                Popup("Help", HelpLines());
                break;
            case "stats" or "tracker":
                Popup("Reading tracker", TrackerView.Lines(_lib, _books, _goals), center: true);
                break;
            case "settings" or "config" or "set":
                OpenSettings();
                break;
            case "export" when arg.Length > 0:
                try { Message = $"Exported {_lib.ExportSessions(arg)} session(s) to {arg}"; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Message = e.Message; }
                break;
            case "noh" or "nohlsearch":
                _query = null;
                break;
            case "import":
            {
                var dir = AppPaths.EpyDir;
                if (dir == null) Message = "No epy data found (~/.epy)";
                else
                {
                    try { Message = _lib.ImportEpy(dir); }
                    catch (Exception e) { Message = "Import failed: " + e.Message; }
                    Reload();
                }
                break;
            }
            default:
                Message = $"Not an editor command: {line.Trim()}";
                break;
        }
        return false;
    }

    /// <summary>The list and the prompt of <c>folio --catalog</c>, then back to the library with the last new book selected.</summary>
    void OpenCatalog(string words = "")
    {
        ICatalog catalog;
        try
        {
            try { catalog = Libraries.AddOn<ICatalog>("opds"); }
            catch (BookException e) when (e.AddOn is { } addOn && Program.Offer(_term, _scr, _cfg, addOn))
            {
                Libraries.Download(addOn);
                catalog = Libraries.AddOn<ICatalog>(addOn);
            }
        }
        catch (BookException e)
        {
            Message = e.Message.ReplaceLineEndings(" ");
            return;
        }
        string? last = null;
        // ponytail: Ctrl-C does not stop a download here, it ends after 10 minutes at most; give ICatalog.Run a CancellationToken if that matters
        _term.Suspend(() =>
        {
            int result = catalog.Run(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), AppPaths.Books, Console.In, Console.Out, path => Program.AddDownloaded(_lib, last = path));
            if (result == 0) return;
            Console.Write("\nEnter = back to the library: "); // the library would hide the error
            Console.ReadLine();
        });
        _scr.Invalidate();
        if (last == null) return;
        // the new book has to be visible
        _filter = "all";
        _tag = null;
        Reload(Lib.PathKey(last));
        Message = $"Added: {Current?.DisplayTitle}";
    }

    void AddFolder(string folder)
    {
        string added;
        try { added = _lib.AddFolder(folder); }
        catch (ArgumentException e)
        {
            Message = e.Message;
            return;
        }
        Rescan();
        Message = $"Watching {AppPaths.ShortPath(added)}. " + Message;
    }

    // --------------------------------------------------------------- main loop
    /// <summary>Returns the path of the book to open, or null to quit.</summary>
    public string? Run()
    {
        while (true)
        {
            Clamp();
            Draw();
            var k = GetKey(wake: true);
            if (k == Key.Wake) continue;
            if (k == Key.Resize)
            {
                _scr.Resize();
                Clamp();
                continue;
            }
            Message = "";

            // count prefix (0 only continues a count)
            if (k.IsDigit && (k.Name != "0" || _count.Length > 0) && _keys.Pending.Length == 0)
            {
                _count += k.Name;
                continue;
            }
            k = _keys.Feed(k);
            if (k == Key.None)
            {
                if (_keys.Pending.Length == 0) _count = "";
                continue;
            }
            int? count = _count.Length > 0 ? int.Parse(_count.Length > 6 ? _count[..6] : _count) : null;
            _count = "";
            int n = count ?? 1;
            int half = Math.Max(1, ListRows / 2);

            var action = _keys.ActionOf(k);
            switch (action)
            {
                case "Down": _cursor += n; break;
                case "Up": _cursor -= n; break;
                case "Top": _cursor = n - 1; break;
                case "Remove": RemoveCurrent(); break;
                case "Bottom": _cursor = count is { } c ? c - 1 : _view.Count - 1; break;
                case "HalfPageDown": _cursor += half; _top += half; break;
                case "HalfPageUp": _cursor -= half; _top = Math.Max(0, _top - half); break;
                case "PageDown": _cursor += ListRows * n; _top += ListRows * n; break;
                case "PageUp": _cursor -= ListRows * n; _top = Math.Max(0, _top - ListRows * n); break;
                case "ScreenTop": _cursor = _top + (n - 1); break;
                case "ScreenMiddle": _cursor = _top + Math.Min(ListRows, _view.Count - _top) / 2; break;
                case "ScreenBottom": _cursor = _top + Math.Min(ListRows, _view.Count - _top) - n; break;
                case "Open":
                {
                    var b = Current;
                    if (b == null) break;
                    if (!b.Exists)
                    {
                        Message = $"File not found: {b.Path}";
                        break;
                    }
                    return b.Path;
                }
                case "Search": StartSearch(backward: false); break;
                case "Help": Popup("Help", HelpLines()); break;
                case "NextMatch" or "PrevMatch":
                    if (_query == null)
                    {
                        Message = "No previous search pattern";
                        break;
                    }
                    bool forward = (action == "NextMatch") != _queryBackward;
                    for (int i = 0; i < n; i++) Search(forward);
                    break;
                case "ClearSearch":
                    if (_query != null) _query = null;
                    else if (_tag != null)
                    {
                        _tag = null;
                        RebuildView();
                    }
                    break;
                case "Filter":
                    _top = 0;
                    SetFilter(Filters[(Array.IndexOf(Filters, _filter) + 1) % Filters.Length]);
                    break;
                case "PrevFilter":
                    _top = 0;
                    SetFilter(Filters[(Array.IndexOf(Filters, _filter) + Filters.Length - 1) % Filters.Length]);
                    break;
                case "Sort":
                    SetSort(Sorts[(Array.IndexOf(Sorts, _sort) + 1) % Sorts.Length]);
                    Message = $"Sort: {_sort}";
                    break;
                case "ReverseSort":
                    Remember(nameof(Settings.LibraryReverseSort), _reverse = !_reverse);
                    RebuildView();
                    break;
                case "Details":
                    if (_scr.Cols < 90) _infoFull = !_infoFull;
                    else Remember(nameof(Settings.ShowDetails), _showInfo = !_showInfo);
                    break;
                case "Covers":
                    if (_store == null) Message = _coversWhy.Length > 0 ? _coversWhy : "Covers are unavailable";
                    else
                    {
                        Remember(nameof(Settings.Covers), _showCovers = !_showCovers);
                        Message = _showCovers ? "Covers on" : "Covers off";
                    }
                    break;
                case "Tracker": Popup("Reading tracker", TrackerView.Lines(_lib, _books, _goals), center: true); break;
                case "Settings": OpenSettings(); break;
                case "ToggleFinished": ToggleFinished(); break;
                case "MarkUnread":
                {
                    var b = Current;
                    if (b == null) break;
                    _lib.SetStatus(b.Key, Status.Unread);
                    Reload();
                    Message = $"Marked unread: {b.DisplayTitle}";
                    break;
                }
                case "ResetTotal":
                {
                    var b = Current;
                    if (b == null) break;
                    _lib.ResetTotal(b.Key);
                    Reload();
                    Message = $"Total: {Fmt.Pct(b.Total).Trim()} → {Fmt.Pct(b.Progress).Trim()}";
                    break;
                }
                case "ResetProgress":
                {
                    var b = Current;
                    if (b != null && Confirm($"Reset reading progress of '{TextWidth.Fit(b.DisplayTitle, 40, pad: false)}'?"))
                    {
                        _lib.ResetProgress(b.Key);
                        Reload();
                        Message = "Progress reset";
                    }
                    break;
                }
                case "Delete": DeleteCurrent(); break;
                case "EditTags": EditTags(); break;
                case "Undo":
                    if (_undo.Count > 0)
                    {
                        var key = _undo.Pop();
                        _lib.UnhideBook(key);
                        Reload(key);
                        Message = "Restored";
                    }
                    else Message = "Already at oldest change";
                    break;
                case "AddFolder":
                {
                    var folder = Ask("Add folder: ", Environment.CurrentDirectory);
                    if (!string.IsNullOrEmpty(folder)) AddFolder(folder);
                    break;
                }
                case "Catalog": OpenCatalog(); break;
                case "Rescan": Rescan(); break;
                case "Command":
                {
                    var line = Ask(":");
                    if (!string.IsNullOrEmpty(line) && Command(line)) return null;
                    break;
                }
                case "Redraw":
                    _scr.Invalidate();
                    Reload();
                    break;
                case "Quit":
                    return null;
            }
        }
    }

    void ToggleFinished()
    {
        var b = Current;
        if (b == null) return;
        if (b.Status == Status.Finished)
        {
            // auto-finished by progress needs an explicit override to undo
            var status = (b.Total ?? 0) >= _lib.FinishedThreshold ? Status.Reading : null;
            _lib.SetStatus(b.Key, status);
            Message = $"Not finished: {b.DisplayTitle}";
        }
        else
        {
            _lib.SetStatus(b.Key, Status.Finished);
            Message = $"Finished: {b.DisplayTitle}";
        }
        Reload();
    }

    void EditTags()
    {
        var b = Current;
        if (b == null || Ask("Your tags: ", string.Join(", ", b.OwnTags), backspaceCancels: false) is not { } text) return;
        _lib.SetOwnTags(b.Key, text);
        Reload();
        Message = $"Tags saved: {b.DisplayTitle}";
    }

    void DeleteCurrent()
    {
        var b = Current;
        if (b == null) return;
        bool url = Ebooks.IsUrl(b.Path), file = !url && File.Exists(b.Path);
        // network and USB drives have no Recycle Bin: Windows deletes the file at once there
        bool recycle = file && OperatingSystem.IsWindows() && Path.GetPathRoot(Path.GetFullPath(b.Path)) is [_, ':', ..] root
            && new DriveInfo(root).DriveType == DriveType.Fixed;
        var (before, after) = file
            ? ("Delete '", $"' (file {(recycle ? "to Recycle Bin" : "permanently")}), progress and bookmarks?")
            : ("Delete progress and bookmarks of '", url ? "' (web page, no file)?" : "' (file is missing)?");
        int room = _scr.Cols - 1 - (before + after + " [y/N] ").Length;
        if (!Confirm(before + TextWidth.Fit(b.DisplayTitle, Math.Clamp(room, 1, 40), pad: false) + after)) return;
        try
        {
            (_store ?? new CoverStore(AppPaths.Covers)).Forget(b.Key);
            if (file)
            {
                // the shell reports a file in use in a window of its own: find out first
                using (File.Open(b.Path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                if (recycle)
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(b.Path,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else File.Delete(b.Path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Message = "Not deleted: " + e.Message;
            return;
        }
        _lib.DeleteBook(b.Key);
        Reload();
        Message = $"Deleted '{TextWidth.Fit(b.DisplayTitle, 40, pad: false)}'";
    }

    void RemoveCurrent()
    {
        var b = Current;
        if (b == null) return;
        _lib.HideBook(b.Key);
        _undo.Push(b.Key);
        Reload();
        Message = $"Removed '{TextWidth.Fit(b.DisplayTitle, 40, pad: false)}' from the list ({_keys.First("Undo")} to undo)";
    }
}
