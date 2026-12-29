using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Folio.Data;
using Folio.Formats;
using Folio.Text;
using Folio.Tui;
using Lib = Folio.Data.Library;

namespace Folio.Reading;

/// <summary>The reader: epy's keys and behaviour, drawn with our own screen.</summary>
public sealed class ReaderView
{
    int SpreadLeft => Math.Clamp(_set.SpreadMargin, 0, 40);
    int SpreadRight => SpreadLeft;
    int SpreadMiddle => Math.Clamp(_set.SpreadGap, 1, 40);
    int MinSpreadCols => SpreadLeft + 22 + SpreadMiddle + 22 + SpreadRight;

    readonly Terminal _term;
    readonly Screen _scr;
    readonly Config _cfg;
    readonly ReaderSettings _set;
    readonly Keymap _km;
    readonly Lib _lib;
    readonly IEbook _book;
    readonly string _key;
    readonly Windows _win;
    readonly bool _seamless;

    // parsed chapters (shared with the letter-counting task)
    readonly Document?[] _docs;
    readonly Task _counting;
    readonly CancellationTokenSource _cts = new();
    long[]? _cumLetters; // letters before each chapter
    long _totalLetters;

    // the current view: one chapter, or the whole book when seamless
    List<Line> _lines = new();
    long[] _prefix = [0]; // letters in _lines[0..i)
    readonly Dictionary<(int, string), int> _anchors = new();
    int[] _chapterStart = [0];
    readonly InlineImages? _images; // null when turned off
    readonly List<int> _starts = [0]; // rows without the 2nd and later rows of an image, and the end
    int _firstChapter; // chapter of _lines[0]
    int _viewWidth = -1;
    int _viewChapter = -1;

    int _chapter, _row, _width, _singleWidth;
    int _spread;
    readonly ThemeConfig _themes;
    readonly Keymap _promptKeys;
    readonly double _idleSeconds;
    int _theme;
    bool _showProgress;
    string _count = "";
    int? _checkpoint;
    string? _status;
    double? _progress;
    readonly Dictionary<char, ReadingState> _marks = new();

    // search
    Regex? _search;
    string _searchText = "";
    bool _searchForward = true;
    List<SearchHit>? _found;
    int _foundIndex = -1;

    // reading time
    readonly DateTime _started = DateTime.Now;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _lastKeyAt;
    double _active;
    double _savedAt;
    ReadingState? _savedState;
    ReadingState? _openedAt;
    int _focus, _focusTop = -1; // a row of the paragraph in focus, and the top row that it belongs to
    bool _moved; // a book that the user only opened has no new position for the other computers
    double? _progressAtStart;
    double? _total; // the furthest point reached

    readonly List<string> _tempFiles = new();
    Speaker? _speaker;
    bool _speaking;

    public ReaderView(Terminal term, Screen scr, Config cfg, Lib lib, IEbook book)
    {
        _term = term;
        _scr = scr;
        _cfg = cfg;
        _set = cfg.Reader;
        _km = cfg.ReaderKeys;
        _promptKeys = cfg.PromptKeys;
        _themes = cfg.Theme;
        _idleSeconds = cfg.Tracker.IdleMinutes * 60.0;
        _lib = lib;
        _book = book;
        _key = Lib.PathKey(book.Path);
        _seamless = _set.SeamlessBetweenChapters;
        _showProgress = _set.ShowProgressIndicator;
        _spread = _set.StartWithDoubleSpread ? 2 : 1;
        _theme = Math.Max(0, _themes.Reader.FindIndex(t => string.Equals(t.Name, _themes.Start, StringComparison.OrdinalIgnoreCase)));
        _images = _set.ImagesInText ? new InlineImages(book) : null;
        _win = new Windows(term, scr, _km, cfg.WindowKeys, () => Theme.Selection, () => Render(flush: false));
        _docs = new Document?[book.ChapterCount];
        _progressAtStart = lib.ProgressOf(_key);
        _total = lib.TotalOf(_key);
        _counting = Task.Run(CountLetters);
    }

    int Rows => _scr.Rows;
    int Cols => _scr.Cols;
    int TextRows => Math.Max(1, _scr.Rows - 1);
    int Page => TextRows * _spread;
    /// <summary>Rows of a page turn. Reading aloud must not repeat lines.</summary>
    int Step => _speaking ? Page : Math.Max(1, Page - Math.Max(0, _set.PageOverlap));

    // ---------------------------------------------------------------- data
    Document Doc(int i)
    {
        var d = Volatile.Read(ref _docs[i]);
        if (d != null) return d;
        try
        {
            d = _book.LoadChapter(i);
        }
        catch (Exception e)
        {
            var b = new DocumentBuilder();
            b.Text($"[Error reading this chapter: {e.Message}]");
            d = b.Finish();
        }
        Interlocked.CompareExchange(ref _docs[i], d, null);
        return _docs[i]!;
    }

    void CountLetters()
    {
        var cum = new long[_docs.Length + 1];
        for (int i = 0; i < _docs.Length; i++)
        {
            if (_cts.IsCancellationRequested) return;
            cum[i + 1] = cum[i] + Doc(i).Letters;
        }
        _totalLetters = Math.Max(1, cum[^1]);
        Volatile.Write(ref _cumLetters, cum);
    }

    void BuildView(int chapter, int width)
    {
        if (_seamless)
        {
            if (_viewWidth == width && _lines.Count > 0) return;
            var lines = new List<Line>();
            _anchors.Clear();
            _chapterStart = new int[_docs.Length + 1];
            for (int i = 0; i < _docs.Length; i++)
            {
                if (Volatile.Read(ref _docs[i]) == null) Loader($"loading contents ({i + 1}/{_docs.Length})");
                Doc(i);
            }
            _images?.Request(_docs.Select((d, i) => (i, d!)));
            for (int i = 0; i < _docs.Length; i++)
            {
                _chapterStart[i] = lines.Count;
                var lay = BuildLayout(i, width);
                foreach (var (id, r) in lay.Anchors) _anchors[(i, id)] = lines.Count + r;
                lines.AddRange(lay.Lines);
                if (i < _docs.Length - 1) lines.Add(new Line("", null, LineKind.Blank) { Chapter = i });
            }
            _chapterStart[^1] = lines.Count;
            _lines = lines;
            _firstChapter = 0;
        }
        else
        {
            if (_viewWidth == width && _viewChapter == chapter) return;
            if (Volatile.Read(ref _docs[chapter]) == null) Loader("loading contents");
            _images?.Request([(chapter, Doc(chapter))]);
            var lay = BuildLayout(chapter, width);
            _lines = lay.Lines;
            _anchors.Clear();
            foreach (var (id, r) in lay.Anchors) _anchors[(chapter, id)] = r;
            _chapterStart = [0, _lines.Count];
            _firstChapter = chapter;
        }
        _viewWidth = width;
        _viewChapter = chapter;
        _prefix = new long[_lines.Count + 1];
        for (int i = 0; i < _lines.Count; i++) _prefix[i + 1] = _prefix[i] + _lines[i].Letters;
        _starts.Clear();
        for (int i = 0; i < _lines.Count; i++)
            if (_lines[i].ImageRow == 0) _starts.Add(i);
        _starts.Add(_lines.Count);
    }

    Layout BuildLayout(int chapter, int width) =>
        Layout.Build(Doc(chapter), width, chapter, _set, _images == null ? null : src => _images.Cells(chapter, src, width, TextRows));

    // Saved positions count an image as one row: its height depends on the window and
    // is not known until the image is loaded.
    int SavedRow(int row) => _starts.BinarySearch(row) is var i && i >= 0 ? i : ~i - 1;
    int ViewRow(int saved) => _starts[Math.Clamp(saved, 0, _starts.Count - 1)];

    /// <summary>New image sizes or another window height: lay out again and keep the top row.</summary>
    void Relayout()
    {
        int top = SavedRow(_row), inImage = _row - ViewRow(top);
        int? checkpoint = _checkpoint is { } c ? SavedRow(c) : null;
        int? focus = _focusTop == _row ? SavedRow(_focus) : null;
        _viewWidth = -1;
        BuildView(_chapter, _width);
        _row = Math.Max(0, Math.Min(ViewRow(top) + inImage, ViewRow(top + 1) - 1));
        _checkpoint = checkpoint is { } s ? ViewRow(s) : null;
        if (focus is { } f && ViewRow(f) >= _row && ViewRow(f) < _row + Page) (_focus, _focusTop) = (ViewRow(f), _row);
        _found = null;
    }

    /// <summary>First and end row of a chapter inside the current view (null when not in view).</summary>
    (int start, int end)? ChapterRows(int chapter)
    {
        if (_seamless) return (_chapterStart[chapter], _chapterStart[chapter + 1]);
        return chapter == _firstChapter ? (0, _lines.Count) : null;
    }

    int CurrentChapter => _seamless ? ChapterAt(_row) : _chapter;

    int ChapterAt(int row)
    {
        if (!_seamless) return _chapter;
        int lo = 0, hi = _docs.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_chapterStart[mid] <= row) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>Go to a place: loads the chapter if needed. <paramref name="row"/> is relative to the chapter.</summary>
    void Go(int chapter, int row = 0, double? rel = null, string? section = null)
    {
        chapter = Math.Clamp(chapter, 0, _docs.Length - 1);
        _chapter = chapter;
        BuildView(chapter, _width);
        var (start, end) = ChapterRows(chapter)!.Value;
        int lines = Math.Max(1, end - start), saved = SavedRow(start);
        int r;
        if (section != null && _anchors.TryGetValue((chapter, section), out var a)) r = a - start;
        else if (rel != null) r = ViewRow(saved + (int)Math.Round(rel.Value * (SavedRow(end) - saved))) - start;
        else if (row < 0) r = Math.Max(0, lines + row);
        else r = ViewRow(saved + row) - start;
        _row = Math.Clamp(start + r, 0, Math.Max(0, _lines.Count - 1));
        _found = null;
    }

    ReadingState State()
    {
        int ch = CurrentChapter;
        var (start, end) = ChapterRows(ch) ?? (0, _lines.Count);
        start = SavedRow(start);
        int rowIn = SavedRow(_row) - start;
        // two columns wrap at another width, so there only the relative position fits the saved width
        int width = _width == _singleWidth ? _singleWidth : -_singleWidth;
        return new ReadingState(ch, width, rowIn, (double)rowIn / Math.Max(1, SavedRow(end) - start));
    }

    double? Progress()
    {
        var cum = Volatile.Read(ref _cumLetters);
        if (cum == null || _lines.Count == 0) return null;
        int upto = Math.Clamp(_row + Page - 1, 0, _lines.Count);
        if (_row == 0 && _firstChapter == 0 && _prefix[upto] < _totalLetters) return 0; // the first page is not read yet
        return Math.Min(1, (cum[_firstChapter] + _prefix[upto]) / (double)_totalLetters); // a split word adds a "-"
    }

    /// <summary>Show the page that reached <paramref name="total"/>: the inverse of <see cref="Progress"/>.</summary>
    void GoToTotal(double total)
    {
        Loader("loading contents");
        try { _counting.Wait(TimeSpan.FromSeconds(30)); } catch (AggregateException) { }
        if (Volatile.Read(ref _cumLetters) is not { } cum) return;
        long letters = (long)Math.Round(total * _totalLetters);
        Go(Array.FindIndex(cum, c => c >= letters) - 1);
        _row = ViewRow(SavedRow(PageTop(_prefix, letters - cum[_firstChapter], Page)));
        _progressAtStart = total; // the skipped part was not read in this session
    }

    /// <summary>Top row of the page whose end is the first to have <paramref name="letters"/> letters before it.</summary>
    public static int PageTop(long[] prefix, long letters, int page)
    {
        int upto = Array.FindIndex(prefix, p => p >= letters);
        if (upto < 0) upto = prefix.Length - 1;
        return Math.Max(0, Math.Min(upto - (page - 1), prefix.Length - 1 - page));
    }

    void Save()
    {
        if (_lines.Count == 0) return;
        try { _counting.Wait(TimeSpan.FromSeconds(30)); } catch (AggregateException) { }
        _progress = Progress() ?? _progress;
        _lib.SaveReadingState(_key, _book.Path, State(), _progress, _book.Meta, _total, _progress == null ? null : _totalLetters);
    }

    // ---------------------------------------------------------------- run
    public void Run()
    {
        _scr.Resize();
        var saved = _lib.GetReadingState(_key);
        _singleWidth = saved != null && saved.TextWidth != 0 ? Math.Abs(saved.TextWidth) : Math.Max(20, _set.DefaultTextWidth);
        if (Cols <= _singleWidth + 4) _singleWidth = Math.Max(20, Cols - 4);
        _width = _singleWidth;
        if (_spread == 2 && !SetSpread(2)) _spread = 1;
        if (saved != null && saved.Chapter < _docs.Length)
            Go(saved.Chapter, saved.Row, rel: saved.RelPctg); // the row is only a fallback: the layout settings may have changed
        else
            Go(0);
        // a finished book has nothing left to read at its total, so reading it again continues at the last position
        if (_total is { } total && total > (_progressAtStart ?? 0) && total < _lib.FinishedThreshold) GoToTotal(total);

        _savedState = _openedAt = State();
        try
        {
            _term.Idle = AutoSave;
            Loop();
        }
        finally
        {
            _term.Idle = null;
            Save();
            Tick();
            _lib.RecordSession(_key, _started, _active, _progressAtStart, _progress);
            Publish();
            _cts.Cancel();
            _images?.Dispose();
            _speaker?.Stop();
            _speaker?.Cleanup();
            foreach (var f in _tempFiles) try { File.Delete(f); } catch (Exception) { }
        }
    }

    /// <summary>Main key loop; returns when the user leaves the book.</summary>
    void Loop()
    {
        Key? pending = null;
        while (true)
        {
            Key k;
            if (pending is { } p)
            {
                k = p;
                pending = null;
            }
            else
            {
                AutoSave();
                if (_images?.Take() == true) Relayout();
                Render(flush: !_term.KeyWaiting); // pictures take longer to send than a held key takes to repeat
                if (_progress is { } now) _total = Math.Max(_total ?? 0, now); // here, not in Render: a search only looks around
                if (_speaking)
                {
                    k = Speak();
                    Tick(idle: false); // listening is reading, however long the page is
                    if (k == Key.None) continue;
                }
                else
                {
                    // redraw once the letter count arrives so the % shows up, and when images arrive
                    bool shownProgress = Volatile.Read(ref _cumLetters) != null;
                    k = _term.ReadKey(wake: () => !shownProgress && Volatile.Read(ref _cumLetters) != null || _images?.Ready == true);
                }
                Tick();
                if (k == Key.Wake) continue;
            }

            if (_checkpoint != null) _checkpoint = null;
            _status = null;

            if (k.IsDigit && _km.Pending.Length == 0)
            {
                _count += k.Name;
                continue;
            }
            k = _km.Feed(k);
            if (k == Key.None)
            {
                if (_km.Pending.Length == 0) _count = "";
                continue;
            }
            int count = _count.Length > 0 ? int.Parse(_count.Length > 6 ? _count[..6] : _count) : 1;
            bool hadCount = _count.Length > 0;
            string countText = _count;
            _count = "";

            if (k == Key.Resize)
            {
                OnResize();
                continue;
            }
            if (_km.Is("Quit", k))
            {
                if (k.Name == "<Esc>" && (hadCount || _found != null))
                {
                    _found = null;
                    continue;
                }
                return;
            }

            pending = Handle(k, count, hadCount, countText);
        }
    }

    void Tick(bool idle = true)
    {
        double now = _clock.Elapsed.TotalSeconds;
        _active += idle ? Math.Min(now - _lastKeyAt, _idleSeconds) : now - _lastKeyAt;
        _lastKeyAt = now;
    }

    /// <summary>Keep the position safe from a crash or a closed window.</summary>
    void AutoSave()
    {
        if (_found != null) return; // a search only looks around
        if (_clock.Elapsed.TotalSeconds - _savedAt >= _set.AutosaveSeconds && State() != _savedState) SaveQuietly();
    }

    /// <summary>One command. May return a key to process next (windows hand keys back).</summary>
    Key? Handle(Key k, int count, bool hadCount, string countText)
    {
        int last = _docs.Length - 1;
        int total = _lines.Count;

        if (_km.ActionOf(k) is { } a && a.StartsWith(Keymap.Command)) return RunCommand(_cfg.KeyBindings.Commands[a[Keymap.Command.Length..]].Trim());
        if (_set.FocusMode && (_km.Is("ScrollDown", k) || _km.Is("ScrollUp", k)) && MoveFocus(_km.Is("ScrollDown", k), count)) return null;
        if (_km.Is("ScrollDown", k))
        {
            if (_spread == 2) return Keymap.Do("PageDown");
            if (count > 1) _checkpoint = _row + TextRows - 1;
            ScrollDown(count);
        }
        else if (_km.Is("ScrollUp", k))
        {
            if (_spread == 2) return Keymap.Do("PageUp");
            if (count > 1) _checkpoint = _row - 1;
            ScrollUp(count);
        }
        else if (_km.Is("HalfScreenDown", k)) ScrollDown(Math.Max(1, TextRows / 2) * count);
        else if (_km.Is("HalfScreenUp", k)) ScrollUp(Math.Max(1, TextRows / 2) * count);
        else if (_km.Is("PageDown", k))
        {
            for (int i = 0; i < count; i++)
            {
                if (_lines.Count - _row > Page) _row += Step;
                else if (!_seamless && _chapter < last) { Go(_chapter + 1); SaveQuietly(); }
                else break;
            }
        }
        else if (_km.Is("PageUp", k))
        {
            for (int i = 0; i < count; i++)
            {
                if (_row == 0 && !_seamless && _chapter > 0)
                {
                    // land on the last full page of the previous chapter, aligned like epy
                    Go(_chapter - 1);
                    _row = Step * ((Math.Max(0, _lines.Count - Page) + Step - 1) / Step);
                    SaveQuietly();
                }
                else if (_row >= Step) _row -= Step;
                else { _row = 0; break; }
            }
        }
        else if (_km.Is("NextChapter", k)) TocStep(+count);
        else if (_km.Is("PrevChapter", k)) TocStep(-count);
        else if (_km.Is("BeginningOfCh", k))
        {
            int n = CurrentToc();
            var pos = n >= 0 ? TocRow(_book.Toc[n]) : null;
            _row = pos ?? (ChapterRows(CurrentChapter)?.start ?? 0);
        }
        else if (_km.Is("EndOfCh", k))
        {
            int n = CurrentToc();
            var next = n + 1 < _book.Toc.Count ? TocRow(_book.Toc[n + 1]) : null;
            var chEnd = ChapterRows(CurrentChapter)!.Value.end;
            if (next is { } nr && nr - TextRows >= (n >= 0 ? TocRow(_book.Toc[n]) ?? 0 : 0)) _row = Math.Max(0, nr - TextRows);
            else _row = Math.Max(ChapterRows(CurrentChapter)!.Value.start, chEnd - TextRows);
        }
        else if (_km.Is("TableOfContents", k)) return ShowToc();
        else if (_km.Is("Metadata", k)) return _win.Text("Metadata", MetadataText(), ["Metadata"]);
        else if (_km.Is("Help", k)) return _win.Text("Help", HelpText(), ["Help"]);
        else if (_km.Is("Enlarge", k))
        {
            if (_spread == 1 && _singleWidth + count < Cols - 4) SetWidth(_singleWidth + count);
        }
        else if (_km.Is("Shrink", k))
        {
            if (_spread == 1 && _singleWidth >= 22) SetWidth(Math.Max(20, _singleWidth - count));
        }
        else if (_km.Is("SetWidth", k))
        {
            if (_spread != 1) return null;
            int usual = Math.Max(20, _set.DefaultTextWidth);
            if (!hadCount) SetWidth(_singleWidth != usual && Cols - 4 >= usual ? usual : Cols - 4);
            else SetWidth(Math.Clamp(count, 20, Cols - 4));
        }
        else if (_km.Is("RegexSearch", k)) return StartSearch();
        else if (_search != null && (_km.Is("NextMatch", k) || _km.Is("PrevMatch", k))) return SearchLoop(_km.Is("NextMatch", k));
        else if (_km.Is("OpenImage", k)) return OpenImage();
        else if (_km.Is("SwitchColor", k))
        {
            if (!hadCount) _theme = (_theme + 1) % _themes.Reader.Count;
            else if (int.TryParse(countText, out int t) && t < _themes.Reader.Count) _theme = t;
            _cfg.Remember(Config.ThemeFile, nameof(ThemeConfig.Start), _themes.Start = Theme.Name);
        }
        else if (_km.Is("AddBookmark", k)) return AddBookmark();
        else if (_km.Is("ShowBookmarks", k)) return ShowBookmarks();
        else if (_km.Is("DefineWord", k)) return DefineWord();
        else if (_km.Is("MarkPosition", k))
        {
            var d = _term.ReadKey();
            if (d.IsDigit) _marks[d.Name[0]] = State();
        }
        else if (_km.Is("JumpToPosition", k))
        {
            var d = _term.ReadKey();
            if (d.IsDigit && _marks.TryGetValue(d.Name[0], out var m))
                Go(m.Chapter, m.Row, rel: m.RelPctg);
        }
        else if (_km.Is("ResetTotal", k))
        {
            if (Progress() is not { } p) return null;
            _status = $" Total: {Percent(_total ?? p)} → {Percent(p)} ";
            _total = p;
            SaveQuietly();
            _lib.ResetTotal(_key);
        }
        else if (_km.Is("ResetProgress", k))
        {
            _status = " Reset the progress and go to the start of the book? [y/N] ";
            Render();
            _status = null;
            if (_term.ReadKey().Name is not ("y" or "Y")) return null;
            _lib.ResetProgress(_key);
            _total = null;
            _progressAtStart = 0;
            Go(0);
            _progress = Progress();
            SaveQuietly();
            _status = " Progress reset ";
        }
        else if (_km.Is("ShowHideProgress", k))
            _cfg.Remember(Config.ReaderFile, nameof(ReaderSettings.ShowProgressIndicator), _set.ShowProgressIndicator = _showProgress = !_showProgress);
        else if (_km.Is("BoldWordStarts", k))
            _cfg.Remember(Config.ReaderFile, nameof(ReaderSettings.BoldWordStarts), _set.BoldWordStarts = !_set.BoldWordStarts);
        else if (_km.Is("FocusMode", k))
        {
            _cfg.Remember(Config.ReaderFile, nameof(ReaderSettings.FocusMode), _set.FocusMode = !_set.FocusMode);
            _status = _set.FocusMode ? $" Focus mode: {_km.First("ScrollDown")} / {_km.First("ScrollUp")} = next / previous paragraph " : " Focus mode off ";
        }
        else if (_km.Is("TTSToggle", k))
        {
            try { _speaker ??= Program.WithAddOn(_term, _scr, _cfg, () => Speaker.Create(_set, _book.Meta.Language)); }
            catch (BookException e)
            {
                _status = " " + e.Message.ReplaceLineEndings(" ") + " ";
                return null;
            }
            if (_speaker == null) return _win.Text("Text to speech", "No TTS engine found.\n\nWindows uses its built-in voices; elsewhere install espeak-ng, mimic or pico2wave, or run: folio --get gtts", ["TTSToggle"]);
            _speaking = true;
        }
        else if (_km.Is("DoubleSpreadToggle", k))
        {
            if (Cols < MinSpreadCols)
                return _win.Text("Screen is too small", $"Min: {MinSpreadCols} cols x 12 rows", ["DoubleSpreadToggle"]);
            var st = State();
            SetSpread(_spread == 1 ? 2 : 1);
            _cfg.Remember(Config.ReaderFile, nameof(ReaderSettings.StartWithDoubleSpread), _set.StartWithDoubleSpread = _spread == 2);
            Go(st.Chapter, rel: st.RelPctg);
        }
        else if (_km.Is("Redraw", k)) _scr.Invalidate();
        return null;
    }

    void SaveQuietly()
    {
        _savedAt = _clock.Elapsed.TotalSeconds;
        _savedState = State();
        try
        {
            _lib.SaveReadingState(_key, _book.Path, State(), Progress() ?? _progress, _book.Meta, _total, _progress == null ? null : _totalLetters);
            Publish();
        }
        catch (Exception) { }
    }

    void Publish()
    {
        if (_moved |= _lines.Count > 0 && State() != _openedAt) _lib.Publish(_key);
    }

    /// <summary>False at the first and the last paragraph: then the key scrolls, also into another chapter.</summary>
    bool MoveFocus(bool down, int count)
    {
        KeepFocus();
        bool moved = false;
        for (; count > 0 && ReadingModes.Move(_lines, _row, _focus, Page, down) is { } next; count--)
        {
            (_row, _focus) = next;
            moved = true;
        }
        _focusTop = _row;
        if (moved || _spread == 2) return moved;
        int limit = Math.Max(0, _lines.Count - TextRows), row = down ? Math.Max(_row, limit) : 0;
        if (row == _row || _focus < row || _focus >= row + Page) return false;
        _row = _focusTop = row; // the empty lines at the start or the end of the text
        return true;
    }

    /// <summary>After any other move, the first paragraph of the page has the focus.</summary>
    void KeepFocus()
    {
        if (_focusTop == _row && _focus < _lines.Count) return;
        (_focus, _focusTop) = (ReadingModes.FirstFocus(_lines, _row, Page), _row);
    }

    void ScrollDown(int count)
    {
        int total = _lines.Count;
        if (_row + count <= total - TextRows) _row += count;
        else if (_row >= total - TextRows && !_seamless && _chapter < _docs.Length - 1)
        {
            Go(_chapter + 1);
            SaveQuietly();
        }
        else _row = Math.Max(_row, total - TextRows);
    }

    void ScrollUp(int count)
    {
        if (_row >= count) _row -= count;
        else if (_row == 0 && !_seamless && _chapter > 0)
        {
            Go(_chapter - 1, row: -TextRows);
            SaveQuietly();
        }
        else _row = 0;
    }

    bool SetSpread(int spread)
    {
        if (spread == 2)
        {
            if (Cols < MinSpreadCols) return false;
            _spread = 2;
            _width = (Cols - SpreadLeft - SpreadMiddle - SpreadRight) / 2;
        }
        else
        {
            _spread = 1;
            _width = _singleWidth;
        }
        _viewWidth = -1;
        return true;
    }

    void SetWidth(int width)
    {
        var st = State();
        double rel = _seamless ? (double)SavedRow(_row) / (_starts.Count - 1) : st.RelPctg ?? 0;
        _singleWidth = width;
        _width = width;
        if (_seamless)
        {
            BuildView(0, _width);
            _row = Math.Clamp(ViewRow((int)Math.Round(rel * (_starts.Count - 1))), 0, Math.Max(0, _lines.Count - 1));
        }
        else Go(st.Chapter, rel: rel);
    }

    void OnResize()
    {
        var st = State();
        _scr.Resize();
        if (_spread == 2 && !SetSpread(2)) SetSpread(1);
        if (_spread == 2) { Go(st.Chapter, rel: st.RelPctg); return; }
        if (Cols <= _singleWidth + 4)
        {
            _singleWidth = Math.Max(20, Cols - 4);
            _width = _singleWidth;
            Go(st.Chapter, rel: st.RelPctg);
        }
        else if (_viewWidth < 0) Go(st.Chapter, rel: st.RelPctg); // no room for two columns any more
        else if (_images != null) Relayout(); // no image is higher than the page
    }

    // ----------------------------------------------------------------- toc
    /// <summary>Row of a TOC entry in the current view, or null when its chapter is not loaded.</summary>
    int? TocRow(TocEntry e)
    {
        var rows = ChapterRows(e.ChapterIndex);
        if (rows == null) return null;
        if (e.Section != null && _anchors.TryGetValue((e.ChapterIndex, e.Section), out var r)) return r;
        return rows.Value.start;
    }

    /// <summary>Index of the TOC entry we are in (epy's find_current_content_index).</summary>
    int CurrentToc()
    {
        int ch = CurrentChapter, n = -1;
        for (int i = 0; i < _book.Toc.Count; i++)
        {
            var e = _book.Toc[i];
            if (e.ChapterIndex < ch) n = i;
            else if (e.ChapterIndex == ch && (TocRow(e) ?? 0) <= _row) n = i;
        }
        return n < 0 && _book.Toc.Count > 0 ? 0 : n;
    }

    void GoToc(TocEntry e)
    {
        if (TocRow(e) is { } r) _row = r;
        else
        {
            Go(e.ChapterIndex, section: e.Section);
            SaveQuietly();
        }
    }

    void TocStep(int delta)
    {
        var toc = _book.Toc;
        if (toc.Count == 0)
        {
            // no TOC: move by chapters
            if (!_seamless) { Go(Math.Clamp(_chapter + delta, 0, _docs.Length - 1)); SaveQuietly(); }
            return;
        }
        int n = CurrentToc();
        if (delta < 0)
        {
            // like epy: H goes to the previous entry, or the start of this one when we are past it
            var cur = TocRow(toc[n]);
            if (cur is { } cr && cr < _row && delta == -1) { _row = cr; return; }
        }
        int target = Math.Clamp(n + delta, 0, toc.Count - 1);
        if (target != n || delta < 0) GoToc(toc[target]);
    }

    Key? ShowToc()
    {
        var toc = _book.Toc;
        if (toc.Count == 0)
            return _win.Text("Table of Contents", "N/A: TableOfContents is unavailable for this book.", ["TableOfContents"]);
        var r = _win.Choice("Table of Contents", toc.Select(e => e.Label).ToList(), Math.Max(0, CurrentToc()), ["TableOfContents"]);
        if (r.Key is { } key) return key;
        if (r.Chosen is { } i) GoToc(toc[i]);
        return null;
    }

    // ------------------------------------------------------------- windows
    string MetadataText()
    {
        var sb = new StringBuilder("[File Info]\n");
        sb.Append("PATH: ").Append(_book.Path).Append('\n');
        if (File.Exists(_book.Path))
            sb.Append("SIZE: ").Append(Math.Round(new FileInfo(_book.Path).Length / 1024.0 / 1024.0, 2)).Append(" MB\n");
        sb.Append(" \n[Book Info]\n");
        var m = _book.Meta;
        void Field(string name, string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) return;
            v = System.Net.WebUtility.HtmlDecode(Regex.Replace(v, "<[^>]*>", ""));
            sb.Append(name).Append(": ").Append(string.Join(' ', v.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Append('\n');
        }
        Field("Title", m.Title);
        Field("Creator", m.Creator);
        Field("Description", m.Description);
        Field("Publisher", m.Publisher);
        Field("Date", m.Date);
        Field("Language", m.Language);
        Field("Format", m.Format);
        Field("Identifier", m.Identifier);
        Field("Source", m.Source);
        Field("Tags", Tags.FromFile(m.Tags));
        sb.Append(" \n[Reading]\n");
        sb.Append($"Chapter: {CurrentChapter + 1}/{_docs.Length}\n");
        sb.Append($"Text width: {_width}\n");
        if (Progress() is { } p) sb.Append($"Progress: {p * 100:0.0}% now, {Math.Max(_total ?? 0, p) * 100:0.0}% total\n");
        return sb.ToString();
    }

    string HelpText()
    {
        var sb = new StringBuilder("Key Bindings:\n");
        var commands = _cfg.KeyBindings.Commands.Select(c => (Keys: _km.KeysOf(Keymap.Command + c.Key), Line: c.Value)).Where(c => c.Keys.Length > 0).ToList();
        int dig = Keymap.Reader.Select(d => _km.KeysOf(d.Action)).Concat(commands.Select(c => c.Keys)).Max(TextWidth.Of) + 2;
        foreach (var (action, _) in Keymap.Reader)
            sb.Append(TextWidth.PadLeft(_km.KeysOf(action), dig)).Append("  ").Append(Regex.Replace(action, "(?<!^)([A-Z])", " $1")).Append('\n');
        if (commands.Count > 0) sb.Append("\nYour commands:\n");
        foreach (var (keys, line) in commands) sb.Append(TextWidth.PadLeft(keys, dig)).Append("  ").Append(line).Append('\n');
        string color = _km.First("SwitchColor"), width = _km.First("SetWidth"), mark = _km.First("MarkPosition"), jump = _km.First("JumpToPosition");
        sb.Append("\nYou can change every key in keys.json.");
        sb.Append($"\nA count before {color} picks a colour theme (0{color} 1{color} 2{color}, see theme.json); before {width} sets the width (60{width}).");
        sb.Append($"\n{mark} + digit marks the position, {jump} + digit jumps back to it.");
        return sb.ToString();
    }

    Key? AddBookmark()
    {
        var name = Prompt.Read(_term, _scr, _promptKeys, " Add bookmark:", () => Render(flush: false), prefixStyle: Theme.Status, textStyle: Style.Default);
        if (string.IsNullOrEmpty(name)) return null;
        if (!_lib.AddBookmark(_key, name, State()))
            return _win.Text("Error: Add Bookmarks", $"Bookmark with name '{name}' already exists.", ["ShowBookmarks"]);
        _status = $" Bookmark added: {name} ";
        return null;
    }

    Key? ShowBookmarks()
    {
        int idx = 0;
        while (true)
        {
            var marks = _lib.Bookmarks(_key);
            if (marks.Count == 0)
                return _win.Text("Bookmarks", "N/A: Bookmarks are not found in this book.", ["ShowBookmarks"]);
            var r = _win.Choice("Bookmarks", marks.Select(m => m.Name).ToList(), idx, ["ShowBookmarks"], allowDelete: true);
            if (r.Delete is { } del)
            {
                _lib.DeleteBookmark(_key, marks[del].Name);
                idx = Math.Max(0, del - 1);
                continue;
            }
            if (r.Key is { } key) return key;
            if (r.Chosen is { } i)
            {
                var b = marks[i].State;
                Go(b.Chapter, b.Row, rel: b.RelPctg);
                SaveQuietly();
            }
            return null;
        }
    }

    Key? DefineWord()
    {
        var client = External.DictionaryClient(_set);
        if (client == null)
            return _win.Text("Dictionary", "No dictionary program found (sdcv, dict or wkdict), or set DictionaryClient in the config.", ["DefineWord"]);
        var word = Prompt.Read(_term, _scr, _promptKeys, " Define:", () => Render(flush: false), prefixStyle: Theme.Status, textStyle: Style.Default);
        if (string.IsNullOrWhiteSpace(word)) return null;
        _win.Busy("Loading...");
        var (ok, text) = External.Define(client, word.Trim());
        return _win.Text(ok ? "Definition: " + word.ToUpperInvariant() : "Error: " + client, text, ["DefineWord"]);
    }

    /// <summary>
    /// A command from keys.json. Folio shows what it prints; with "!" at the start the program gets the terminal,
    /// and with "&amp;" at the end folio does not wait for it.
    /// </summary>
    Key? RunCommand(string line)
    {
        string? word = null;
        if (line.Contains("{word}"))
        {
            word = Prompt.Read(_term, _scr, _promptKeys, " Word:", () => Render(flush: false), prefixStyle: Theme.Status, textStyle: Style.Default)?.Trim();
            if (string.IsNullOrEmpty(word)) return null;
        }
        string? Value(string name) => name switch
        {
            "file" => _book.Path,
            "title" => _book.Meta.Title ?? Path.GetFileNameWithoutExtension(_book.Path),
            "author" => _book.Meta.Creator ?? "",
            "chapter" => CurrentToc() is >= 0 and var n ? _book.Toc[n].Label.Trim() : "",
            "percent" => ((int)((Progress() ?? _progress ?? 0) * 100)).ToString(),
            "text" => PageText("\n\n").Trim(),
            "word" => word,
            _ => null,
        };

        var size = _term.Size;
        try
        {
            var psi = External.Command(line.TrimStart('!').TrimEnd('&'), Value);
            string program = Path.GetFileNameWithoutExtension(psi.FileName);
            if (line.EndsWith('&'))
            {
                External.Start(psi);
                _status = $" Started {program} ";
            }
            else if (line.StartsWith('!'))
            {
                int code = 0;
                _term.Suspend(() =>
                {
                    using var p = Process.Start(psi)!;
                    p.WaitForExit();
                    code = p.ExitCode;
                });
                _lastKeyAt = _clock.Elapsed.TotalSeconds; // this was not reading
                _scr.Invalidate();
                if (code != 0) _status = $" {program}: exit code {code} ";
            }
            else
            {
                using var stop = new CancellationTokenSource();
                var run = Task.Run(() => External.Run(psi, stop.Token));
                _win.Busy($"Running {program}... {_km.First("Quit")} stops it");
                while (!run.IsCompleted)
                    if (_km.Is("Quit", _term.ReadKey(timeoutMs: 50))) stop.Cancel();
                var (ok, output, error) = run.GetAwaiter().GetResult();
                if (!ok) return _win.Text("Error: " + program, error, []);
                var text = External.Decode(output).TrimEnd();
                if (text.Length > 0) return _win.Text(program, text, []);
                _status = $" {program} finished ";
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return _win.Text("Error: command", e.Message, []);
        }
        return _term.Size == size ? null : Key.Resize;
    }

    Key? OpenImage()
    {
        var viewer = External.ImageViewer(_set);
        if (viewer == null) return null;
        var rows = new List<int>();
        for (int r = _row; r < Math.Min(_lines.Count, _row + Page + 1); r++)
            if (_lines[r].Kind == LineKind.Image && (r == _row || _lines[r].ImageRow == 0)) rows.Add(r);
        if (rows.Count == 0) return null;

        int pick = 0;
        if (rows.Count > 1)
        {
            // choose with ScrollDown / ScrollUp, open with Follow
            while (true)
            {
                Render(flush: false);
                int rel = rows[pick] - _row;
                int y = rel % TextRows;
                int x = (rel / TextRows == 0 ? TextX() : TextXAlt()) + _width / 2;
                _scr.Cursor = (y, x);
                _scr.Flush();
                _scr.Cursor = null;
                var k = _km.Feed(_term.ReadKey());
                if (_km.Is("Quit", k)) return null;
                if (_km.Is("Follow", k)) break;
                if (_km.Is("ScrollDown", k)) pick = (pick + 1) % rows.Count;
                else if (_km.Is("ScrollUp", k)) pick = (pick + rows.Count - 1) % rows.Count;
            }
        }

        var line = _lines[rows[pick]];
        try
        {
            var img = _book.GetImage(line.Chapter, line.ImageSrc ?? "");
            if (img == null) return _win.Text("Error Opening Image", $"Image not found: {line.ImageSrc}", []);
            if (External.ImageExtension(img.Value.Data) is not { } ext)
                return _win.Text("Error Opening Image", $"Not a supported picture (jpg, png, gif, bmp, webp): {line.ImageSrc}", []);
            var file = Path.Combine(Path.GetTempPath(), $"folio-{Guid.NewGuid():N}{ext}");
            File.WriteAllBytes(file, img.Value.Data);
            _tempFiles.Add(file);
            External.OpenImage(viewer, file);
            _status = " Opened " + img.Value.Name + " ";
        }
        catch (Exception e)
        {
            return _win.Text("Error Opening Image", e.Message, []);
        }
        return null;
    }

    // -------------------------------------------------------------- search
    Key? StartSearch()
    {
        var text = Prompt.Read(_term, _scr, _promptKeys, " Regex:", () => Render(flush: false), prefixStyle: Theme.Status, textStyle: Style.Default);
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            text = text.Normalize(); // book text is normalized too
            _search = new Regex(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            _searchText = text;
        }
        catch (ArgumentException e)
        {
            _search = null;
            return _win.Text("!Regex Error", e.Message, []);
        }
        return SearchLoop(forward: true, fresh: true);
    }

    List<SearchHit> FindAll() => _search == null ? new() : TextSearch.FindAll(_lines, _search);

    /// <summary>
    /// Search mode (like epy): NextMatch / PrevMatch step through results and on into other
    /// chapters, Quit leaves it; any other key leaves it and is handled normally.
    /// </summary>
    Key? SearchLoop(bool forward, bool fresh = false)
    {
        _searchForward = forward;
        int chaptersTried = 0;
        int originChapter = _chapter, originRow = _row;
        bool shownAny = false;
        var found = FindAll();
        int idx;
        if (fresh || _found == null || _foundIndex < 0)
            idx = forward ? found.FindIndex(f => f.Row >= _row) : found.FindLastIndex(f => f.Row < _row + Page);
        else
            idx = _foundIndex + (forward ? 1 : -1);

        while (true)
        {
            if (idx < 0 || idx >= found.Count)
            {
                // nothing more here: next / previous chapter
                bool more = !_seamless && (forward ? _chapter < _docs.Length - 1 : _chapter > 0) && chaptersTried < _docs.Length;
                if (!more)
                {
                    // nothing found on the way: back to where the search started
                    if (!shownAny && !_seamless && _chapter != originChapter) Go(originChapter);
                    if (!shownAny) _row = originRow;
                    _found = null;
                    _status = (shownAny ? " Finished searching: " : " Pattern not found: ") + _searchText + " ";
                    return null;
                }
                chaptersTried++;
                Go(_chapter + (forward ? 1 : -1));
                found = FindAll();
                idx = forward ? (found.Count > 0 ? 0 : -1) : found.Count - 1;
                continue;
            }

            _found = found;
            _foundIndex = idx;
            shownAny = true;
            int target = found[idx].Row;
            while (target >= _row + Page) _row += Page;
            while (target < _row) _row = Math.Max(0, _row - Page);
            _status = $" Searching: {_searchText} --- Res {idx + 1}/{found.Count} Ch {CurrentChapter + 1}/{_docs.Length} ";
            Render();
            var k = _km.Feed(_term.ReadKey(wake: () => _images?.Ready == true));
            Tick();
            if (k == Key.None) continue;
            if (_km.Is("NextMatch", k)) { _searchForward = true; forward = true; idx++; continue; }
            if (_km.Is("PrevMatch", k)) { _searchForward = false; forward = false; idx--; continue; }
            if (k == Key.Resize || k == Key.Wake)
            {
                if (k == Key.Resize) OnResize();
                else if (_images!.Take()) Relayout();
                found = FindAll();
                idx = Math.Clamp(idx, 0, Math.Max(0, found.Count - 1));
                continue;
            }
            _found = null;
            _status = null;
            if (_km.Is("Quit", k))
            {
                _search = null;
                return null;
            }
            SaveQuietly();
            return k;
        }
    }

    // ----------------------------------------------------------------- tts
    /// <summary>The text on the screen, with <paramref name="gap"/> for an empty line.</summary>
    string PageText(string gap)
    {
        var sb = new StringBuilder();
        for (int r = _row; r < Math.Min(_lines.Count, _row + Page); r++)
        {
            var l = _lines[r];
            if (l.Kind is LineKind.Image or LineKind.Decoration) continue;
            if (string.IsNullOrWhiteSpace(l.Text)) sb.Append(gap);
            else if (l.Text.EndsWith(Layout.SoftBreak)) sb.Append(l.Text.TrimStart()[..^2]); // the word goes on
            else sb.Append(l.Text.Trim()).Append(' ');
        }
        return sb.ToString();
    }

    Key Speak()
    {
        var text = PageText("\n. \n");
        _scr.Put(Rows - 1, 0, " Speaking! ", Theme.Status);
        _scr.Flush();
        try
        {
            _speaker!.Speak(text);
            while (true)
            {
                var k = _term.ReadKey(timeoutMs: 200);
                if (k == Key.None)
                {
                    if (!_speaker.IsDone) continue;
                    // page done: turn it and keep going, stop at the end of the book
                    bool atEnd = _lines.Count - _row <= Page && (_seamless || _chapter == _docs.Length - 1);
                    if (atEnd) _speaking = false;
                    else Handle(Keymap.Do("PageDown"), 1, false, "");
                    return Key.None;
                }
                if (_km.Is("Quit", k) || _km.Is("TTSToggle", k))
                {
                    _speaker.Stop();
                    _speaking = false;
                    return Key.None;
                }
                if (_km.Is("PageUp", k) || _km.Is("PageDown", k) || _km.Is("ScrollUp", k) || _km.Is("ScrollDown", k) || k == Key.Resize)
                {
                    _speaker.Stop();
                    return k;
                }
            }
        }
        catch (Exception e)
        {
            _speaking = false;
            _status = " TTS error: " + e.Message + " ";
            return Key.None;
        }
        finally
        {
            _speaker?.Cleanup();
        }
    }

    // -------------------------------------------------------------- render
    int TextX() => _spread == 1 ? Math.Max(0, (Cols - _width) / 2) : SpreadLeft;
    int TextXAlt() => SpreadLeft + _width + SpreadMiddle;

    ReaderTheme Theme => _themes.Reader[_theme];
    Style ThemeStyle() => new(Theme.Foreground.Value, Theme.Background.Value);

    void Loader(string sub)
    {
        _scr.Base = ThemeStyle();
        _scr.Clear();
        int mid = (Rows - 1) / 2;
        _scr.Put(mid, 0, TextWidth.Center("⌛", Cols));
        _scr.Put(mid + 1, 0, TextWidth.Center(sub, Cols));
        _scr.Flush();
    }

    static string Percent(double p) => $"{(int)(p * 100)}%";

    public void Render(bool flush = true)
    {
        if (_scr.Resize()) { }
        _scr.Base = ThemeStyle();
        _scr.Clear();
        if (Cols < 22 || Rows < 4)
        {
            _scr.Put(0, 0, "Screen too small");
            if (flush) _scr.Flush();
            return;
        }
        if (_set.FocusMode) KeepFocus();
        int x = TextX();
        for (int i = 0; i < TextRows; i++)
        {
            DrawLine(i, x, _row + i);
            if (_spread == 2) DrawLine(i, TextXAlt(), _row + TextRows + i);
        }

        if (_count.Length > 0) _scr.Put(0, 0, _count);
        _progress = Progress() ?? _progress;
        int room = Cols - _width - (_spread == 1 ? x : TextXAlt()); // columns right of the text
        if (_showProgress && _progress is { } p && room > 4)
        {
            string total = Percent(Math.Max(_total ?? 0, p)), now = Percent(p);
            if (room > 10) (total, now) = ($"total {total,4}", $"now {now,4}");
            _scr.Put(0, Cols - total.Length, total);
            _scr.Put(1, Cols - now.Length, now);
        }
        if (_status != null) _scr.Put(Rows - 1, 0, TextWidth.Fit(_status, Cols - 1, pad: false), Theme.Status);
        if (flush) _scr.Flush();
    }

    void DrawLine(int y, int x, int idx)
    {
        if (idx < 0 || idx >= _lines.Count) return;
        var line = _lines[idx];
        string text = line.Text;
        bool drawn = line.ImageCells.Rows > 0 && _images!.DrawRow(_scr, y, x + (_width - line.ImageCells.Cols) / 2, line);
        var panel = new Style(Bg: line.Code ? Theme.CodeBackground.Value : -1);
        if (line.Code) _scr.Fill(y, x, _width, panel);
        if (text.Length == 0) return;

        // search hits on this line: (start, end, current)
        List<(int s, int e, bool cur)>? hits = null;
        if (_found != null)
        {
            for (int i = 0; i < _found.Count; i++)
            {
                foreach (var (row, c, len) in _found[i].Parts)
                    if (row == idx) (hits ??= new()).Add((c, c + len, i == _foundIndex));
            }
        }
        if (drawn && hits == null) return; // a search hit in the alt text shows on top of the image
        bool underlineRow = _checkpoint == idx;

        var bold = _set.BoldWordStarts ? ReadingModes.BoldStarts(line, idx > 0 && _lines[idx - 1].SplitsWord) : null;
        // a search looks at the whole page
        bool dim = _set.FocusMode && _found == null && !ReadingModes.SameParagraph(line, _lines[_focus]);
        Style At(int i)
        {
            var st = StyleAt(line, i, hits, underlineRow);
            if (dim) return st with { Fg = ReadingModes.Dim(Theme.Foreground.Value, Theme.Background.Value), Attr = st.Attr & ~Attr.Bold };
            return bold?[i] == true ? st.With(Attr.Bold) : st;
        }

        int col = x;
        int runStart = 0;
        Style runStyle = At(0);
        for (int i = 1; i <= text.Length; i++)
        {
            if (i < text.Length && char.IsLowSurrogate(text[i])) continue;
            Style st = i < text.Length ? At(i) : default;
            if (i == text.Length || st != runStyle)
            {
                col = _scr.Put(y, col, text[runStart..i], runStyle);
                runStart = i;
                runStyle = st;
            }
        }
        if (underlineRow && col < x + _width)
            _scr.Put(y, col, new string(' ', x + _width - col), panel.With(Attr.Underline));
    }

    Style StyleAt(Line line, int i, List<(int s, int e, bool cur)>? hits, bool underline)
    {
        var ts = line.StyleAt(i);
        var a = Attr.None;
        if ((ts & TextStyle.Bold) != 0) a |= Attr.Bold;
        if ((ts & TextStyle.Italic) != 0) a |= Attr.Italic;
        if ((ts & TextStyle.Underline) != 0 || underline) a |= Attr.Underline;
        bool current = false;
        if (hits != null)
            foreach (var (s, e, cur) in hits)
                if (i >= s && i < e)
                {
                    if (cur) current = true;
                    else a |= Attr.Underline;
                }
        var st = LineStyle(line, ts, a);
        return current ? st.Over(Theme.Selection) : st;
    }

    Style LineStyle(Line line, TextStyle ts, Attr a)
    {
        if (line.Code || (ts & TextStyle.Code) != 0)
            return new Style(((ts & TextStyle.Comment) != 0 ? Theme.CodeComment : (ts & TextStyle.String) != 0 ? Theme.CodeString
                : (ts & TextStyle.Keyword) != 0 ? Theme.CodeKeyword : Theme.CodeForeground).Value, Theme.CodeBackground.Value, a);
        return new Style(line.Kind == LineKind.Heading ? Theme.Heading.Value : -1, Attr: a);
    }
}
