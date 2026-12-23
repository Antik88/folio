using Folio.Data;
using Folio.Text;
using Folio.Tui;

namespace Folio.Reading;

/// <summary>epy-style boxed windows drawn over the page: choice lists and scrollable text.</summary>
public sealed class Windows
{
    readonly Terminal _term;
    readonly Screen _scr;
    readonly Keymap _km, _own;
    readonly Func<Style> _selected;
    readonly Action _background;

    /// <summary>Keys that close any window and are handed back to the reader.</summary>
    static readonly string[] WindowActions = ["TableOfContents", "Metadata", "Help"];

    public Windows(Terminal term, Screen scr, Keymap km, Keymap own, Func<Style> selected, Action background)
    {
        _term = term;
        _scr = scr;
        _km = km;
        _own = own;
        _selected = selected;
        _background = background;
    }

    bool IsWindowKey(Key k, string[] own) =>
        k == Key.Resize || WindowActions.Any(a => !own.Contains(a) && _km.Is(a, k));

    bool IsAny(Key k, string[] actions) => actions.Any(a => _km.Is(a, k));

    public readonly record struct ChoiceResult(Key? Key, int? Chosen, int? Delete);

    /// <summary>
    /// A list to pick from. Returns the chosen index, an index to delete
    /// (when <paramref name="allowDelete"/>), or a key that opens another window.
    /// </summary>
    public ChoiceResult Choice(string title, IReadOnlyList<string> items, int index, string[] toggle, bool allowDelete = false)
    {
        string count = "";
        int top = 0;
        index = Math.Clamp(index, 0, Math.Max(0, items.Count - 1));
        while (true)
        {
            _scr.Resize();
            int rows = _scr.Rows, cols = _scr.Cols;
            int y0 = 2, x0 = 2, h = rows - 4, w = cols - 4;
            _background();
            _scr.Box(y0, x0, h, w, Style.Default);
            string t = TextWidth.Fit(title, cols - 8, pad: false);
            _scr.Put(y0 + 1, x0 + 2, t);
            _scr.Put(y0 + 2, x0 + 2, new string('-', TextWidth.Of(t)));
            if (allowDelete) _scr.Put(y0 + 3, x0 + 2, $"HINT: Press '{_own.First("Delete")}' to delete.");
            int listTop = y0 + 4 + (allowDelete ? 1 : 0);
            int listRows = Math.Max(1, rows - 5 - listTop + 1);
            if (index < top) top = index;
            if (index >= top + listRows) top = index - listRows + 1;
            for (int i = 0; i < listRows && top + i < items.Count; i++)
            {
                int n = top + i;
                bool sel = n == index;
                string text = (sel ? ">>" : "  ") + items[n].Replace('\n', ' ');
                text = TextWidth.Fit(text, w - 6, pad: false);
                _scr.Put(listTop + i, x0 + 4, text, sel ? _selected() : Style.Default);
            }
            _scr.Flush();

            var k = _km.Feed(_term.ReadKey());
            if (k.IsDigit)
            {
                count += k.Name;
                continue;
            }
            int c = count.Length > 0 ? int.Parse(count.Length > 6 ? count[..6] : count) : 1;
            count = "";
            if (_km.Is("Quit", k) || IsAny(k, toggle)) return new(null, null, null);
            if (_km.Is("ScrollUp", k) || _km.Is("PageUp", k)) index = Math.Max(0, index - c);
            else if (_km.Is("ScrollDown", k) || _km.Is("PageDown", k)) index = Math.Min(items.Count - 1, index + c);
            else if (_km.Is("HalfScreenUp", k)) index = Math.Max(0, index - listRows / 2);
            else if (_km.Is("HalfScreenDown", k)) index = Math.Min(items.Count - 1, index + listRows / 2);
            else if (_km.Is("Follow", k)) return new(null, index, null);
            else if (_km.Is("BeginningOfCh", k)) index = 0;
            else if (_km.Is("EndOfCh", k)) index = items.Count - 1;
            else if (allowDelete && _own.Is("DeleteNow", k)) return new(null, null, index);
            else if (allowDelete && _own.Is("Delete", k))
            {
                if (YesNo($"Delete '{items[index]}'?")) return new(null, null, index);
            }
            else if (IsWindowKey(k, toggle)) return new(k, index, null);
        }
    }

    public bool YesNo(string question)
    {
        int index = 0;
        string[] options = [$"Yes ({_own.First("Yes")})", $"No ({_own.First("No")})"];
        while (true)
        {
            _scr.Resize();
            int rows = _scr.Rows, cols = _scr.Cols;
            _background();
            _scr.Box(2, 2, rows - 4, cols - 4, Style.Default);
            string t = TextWidth.Fit(question, cols - 8, pad: false);
            _scr.Put(3, 4, t);
            _scr.Put(4, 4, new string('-', TextWidth.Of(t)));
            for (int i = 0; i < options.Length; i++)
                _scr.Put(6 + i, 6, (i == index ? ">>" : "  ") + options[i], i == index ? _selected() : Style.Default);
            _scr.Flush();
            var k = _km.Feed(_term.ReadKey());
            if (_own.Is("Yes", k)) return true;
            if (_own.Is("No", k) || _km.Is("Quit", k)) return false;
            if (_km.Is("ScrollDown", k) || _km.Is("PageDown", k)) index = 1;
            else if (_km.Is("ScrollUp", k) || _km.Is("PageUp", k)) index = 0;
            else if (_km.Is("Follow", k)) return index == 0;
        }
    }

    /// <summary>Scrollable text. Returns a key that opens another window, or null.</summary>
    public Key? Text(string title, string text, string[] toggle)
    {
        int y = 0;
        while (true)
        {
            _scr.Resize();
            int rows = _scr.Rows, cols = _scr.Cols;
            int hi = rows - 4, wi = cols - 4;
            var lines = new List<string>();
            foreach (var raw in text.Replace("\r", "").Split('\n'))
            {
                if (raw.Trim().Length == 0) { lines.Add(""); continue; }
                int indent = raw.Length - raw.TrimStart().Length;
                foreach (var l in TextWidth.Wrap(raw.Trim(), Math.Max(10, wi - 6 - indent)))
                    lines.Add(new string(' ', indent) + l);
            }
            int padHi = Math.Max(1, rows - 10);
            int maxY = Math.Max(0, lines.Count - padHi);
            y = Math.Clamp(y, 0, maxY);

            _background();
            _scr.Box(2, 2, hi, wi, Style.Default);
            string t = TextWidth.Fit(title, cols - 8, pad: false);
            _scr.Put(3, 4, t);
            _scr.Put(4, 4, new string('-', TextWidth.Of(t)));
            for (int i = 0; i < padHi && y + i < lines.Count; i++)
                _scr.Put(6 + i, 5, TextWidth.Fit(lines[y + i], wi - 6, pad: false));
            _scr.Flush();

            var k = _km.Feed(_term.ReadKey());
            if (_km.Is("Quit", k) || IsAny(k, toggle)) return null;
            if (_km.Is("ScrollUp", k)) y--;
            else if (_km.Is("ScrollDown", k)) y++;
            else if (_km.Is("PageUp", k) || _km.Is("HalfScreenUp", k)) y -= padHi;
            else if (_km.Is("PageDown", k) || _km.Is("HalfScreenDown", k)) y += padHi;
            else if (_km.Is("BeginningOfCh", k)) y = 0;
            else if (_km.Is("EndOfCh", k)) y = maxY;
            else if (IsWindowKey(k, toggle)) return k;
        }
    }

    /// <summary>A small centred "Loading..." box (for slow external programs).</summary>
    public void Busy(string text)
    {
        int h = 5, w = Math.Max(16, TextWidth.Of(text) + 6);
        int y = (_scr.Rows - h) / 2, x = (_scr.Cols - w) / 2;
        _scr.Box(y, x, h, w, Style.Default);
        _scr.Put(y + (h - 1) / 2, x + (w - TextWidth.Of(text)) / 2, text);
        _scr.Flush();
    }
}
