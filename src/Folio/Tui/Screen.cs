using System.Text;
using Folio.Text;

namespace Folio.Tui;

[Flags]
public enum Attr : byte
{
    None = 0,
    Bold = 1,
    Dim = 2,
    Italic = 4,
    Underline = 8,
    Reverse = 16,
}

/// <summary>
/// Colours: -1 is the terminal default, 0..255 the xterm palette,
/// and <see cref="Rgb"/> values 24-bit colour.
/// </summary>
public readonly record struct Style
{
    // stored +1 so that default(Style) means "terminal default colours", not black
    readonly int _fg, _bg;

    public Style(int Fg = -1, int Bg = -1, Attr Attr = Attr.None)
    {
        _fg = Fg + 1;
        _bg = Bg + 1;
        this.Attr = Attr;
    }

    public int Fg { get => _fg - 1; init => _fg = value + 1; }
    public int Bg { get => _bg - 1; init => _bg = value + 1; }
    public Attr Attr { get; init; }

    public const int RgbFlag = 0x1000000;
    public static int Rgb(int r, int g, int b) => RgbFlag | (r << 16) | (g << 8) | b;
    public static readonly Style Default = new();

    /// <summary>The usual RGB value of a colour; terminals may show 0..15 differently.</summary>
    public static (int R, int G, int B) ToRgb(int c)
    {
        if ((c & RgbFlag) != 0) return ((c >> 16) & 0xFF, (c >> 8) & 0xFF, c & 0xFF);
        if (c >= 232) return (8 + 10 * (c - 232), 8 + 10 * (c - 232), 8 + 10 * (c - 232));
        if (c >= 16) return (Screen.Cube[(c - 16) / 36], Screen.Cube[(c - 16) / 6 % 6], Screen.Cube[(c - 16) % 6]);
        if (c == 7) return (192, 192, 192);
        int on = c < 8 ? 128 : 255, off = c == 8 ? 128 : 0;
        return ((c & 1) != 0 ? on : off, (c & 2) != 0 ? on : off, (c & 4) != 0 ? on : off);
    }

    /// <summary>False for the terminal default.</summary>
    public static bool IsLight(int c)
    {
        if (c < 0) return false;
        var (r, g, b) = ToRgb(c);
        return r * 299 + g * 587 + b * 114 > 127_500;
    }

    public Style With(Attr a) => this with { Attr = Attr | a };
    /// <summary>This style with the colours and attributes that <paramref name="top"/> sets.</summary>
    public Style Over(Style top) => new(top.Fg >= 0 ? top.Fg : Fg, top.Bg >= 0 ? top.Bg : Bg, Attr | top.Attr);
    public Style Fore(int fg) => this with { Fg = fg };
}

/// <summary>
/// An off-screen grid of cells; <see cref="Flush"/> writes only what changed
/// since the last frame, in one write, so redraws do not flicker.
/// </summary>
public sealed class Screen
{
    struct Cell
    {
        public string Ch; // "" = right half of a wide character
        public Style St;
        public (Picture Img, int Row, int Col)? Pic; // drawn over this cell

        public bool Same(in Cell o) => Ch == o.Ch && St == o.St;
    }

    readonly Terminal _term;
    Cell[] _back = [];
    Cell[] _front = [];
    bool _full = true;

    public int Rows { get; private set; }
    public int Cols { get; private set; }

    /// <summary>Colours used where a style says "default" (the reader's colour themes).</summary>
    public Style Base { get; set; } = Style.Default;

    public bool TrueColor { get; set; } = true;
    public (int y, int x)? Cursor { get; set; }

    public Screen(Terminal term)
    {
        _term = term;
        Resize();
    }

    public bool Resize()
    {
        var (rows, cols) = _term.Size;
        if (rows == Rows && cols == Cols && _back.Length == rows * cols) return false;
        Rows = Math.Max(1, rows);
        Cols = Math.Max(1, cols);
        _back = new Cell[Rows * Cols];
        _front = new Cell[Rows * Cols];
        _full = true;
        Clear();
        return true;
    }

    /// <summary>Repaint everything on the next flush (Ctrl-L, after external programs).</summary>
    public void Invalidate() => _full = true;

    public void Clear()
    {
        var c = new Cell { Ch = " ", St = Base };
        Array.Fill(_back, c);
        Cursor = null;
    }

    Style Merge(Style s) => new(s.Fg == -1 ? Base.Fg : s.Fg, s.Bg == -1 ? Base.Bg : s.Bg, s.Attr | Base.Attr);

    /// <summary>Write text at (y, x); returns the column after it. Clipped at the right edge.</summary>
    public int Put(int y, int x, string s, Style style = default)
    {
        if (y < 0 || y >= Rows || s.Length == 0) return x;
        style = Merge(style);
        foreach (var r in s.EnumerateRunes())
        {
            if (x >= Cols) break;
            int w = TextWidth.Of(r);
            if (w == 0)
            {
                // combining mark: join the previous cell
                if (x > 0 && x - 1 < Cols && r.Value >= 0x20 && r.Value != Layout.SoftHyphen)
                {
                    ref var prev = ref _back[y * Cols + x - 1];
                    // compose: terminals draw "ў" better than "у" + breve
                    if (prev.Ch.Length > 0) prev.Ch = (prev.Ch + r).Normalize();
                }
                continue;
            }
            if (x < 0) { x += w; continue; }
            if (w == 2 && x + 1 >= Cols)
            {
                Set(y, x, " ", style);
                x++;
                break;
            }
            string ch = r.Value < 0x20 || r.Value == 0x7F ? " " : r.ToString();
            Set(y, x, ch, style);
            if (w == 2) Set(y, x + 1, "", style);
            x += w;
        }
        return x;
    }

    void Set(int y, int x, string ch, Style st)
    {
        int i = y * Cols + x;
        // breaking up a wide character: blank its other half
        if (_back[i].Ch.Length == 0 && ch.Length > 0 && x > 0) _back[i - 1].Ch = " ";
        else if (ch.Length > 0 && x + 1 < Cols && _back[i + 1].Ch.Length == 0 && _back[i].Ch.Length > 0 && TextWidth.Of(_back[i].Ch) == 2)
            _back[i + 1].Ch = " ";
        _back[i].Ch = ch;
        _back[i].St = st;
        _back[i].Pic = null;
    }

    public void Fill(int y, int x, int width, Style style, char ch = ' ')
    {
        if (y < 0 || y >= Rows) return;
        style = Merge(style);
        for (int i = Math.Max(0, x); i < Math.Min(Cols, x + width); i++) Set(y, i, ch.ToString(), style);
    }

    /// <summary>Change the style of cells already written (like curses chgat).</summary>
    public void Restyle(int y, int x, int width, Func<Style, Style> f)
    {
        if (y < 0 || y >= Rows) return;
        for (int i = Math.Max(0, x); i < Math.Min(Cols, x + width); i++)
            _back[y * Cols + i].St = f(_back[y * Cols + i].St);
    }

    /// <summary>One row of a picture. What is written over it later covers it.</summary>
    public void PutPicture(int y, int x, Picture img, int row)
    {
        for (int i = 0; i < img.Cols; i++)
        {
            if (y < 0 || y >= Rows || x + i < 0 || x + i >= Cols) continue;
            // Not a space: the Windows console does not send a cell that it thinks is unchanged,
            // so a space written here later would not remove the picture.
            PutPixel(y, x + i, "▀", img.Color, img.Color);
            _back[y * Cols + x + i].Pic = (img, row, i);
        }
    }

    /// <summary>Send the visible parts of the pictures that changed.</summary>
    void AppendPictures(StringBuilder sb)
    {
        bool any = false;
        for (int i = 0; i < _back.Length; i++)
        {
            if (_back[i].Pic is not { } p) continue;
            int start = i;
            bool changed = false;
            for (int end = (i / Cols + 1) * Cols; i < end && _back[i].Pic == (p.Img, p.Row, p.Col + i - start); i++)
                changed |= _full || _front[i].Pic != _back[i].Pic;
            if (changed)
            {
                // The Windows console passes a picture on at once, to the place where the last text it sent ended:
                // send the text first (with an empty command), then write the cell to the left again.
                if (!any) sb.Append("\x1b]1337;\a");
                any = true;
                int x = start % Cols, left = Math.Max(0, x - 1);
                sb.Append("\x1b[").Append(start / Cols + 1).Append(';').Append(left + 1).Append('H');
                if (x > 0)
                {
                    AppendSgr(sb, _back[start - 1].St);
                    sb.Append(_back[start - 1].Ch);
                }
                sb.Append(p.Img.Code(p.Row, p.Col, i - start));
            }
            i--;
        }
        if (any) sb.Append("\x1b[0m");
    }

    /// <summary>A 24-bit coloured cell, e.g. a half-block pixel pair.</summary>
    public void PutPixel(int y, int x, string ch, int fgRgb, int bgRgb)
    {
        if (y < 0 || y >= Rows || x < 0 || x >= Cols) return;
        Set(y, x, ch, new Style(fgRgb, bgRgb));
    }

    public void Box(int y, int x, int h, int w, Style style)
    {
        if (h < 2 || w < 2) return;
        Put(y, x, "┌" + new string('─', w - 2) + "┐", style);
        for (int i = 1; i < h - 1; i++)
        {
            Put(y + i, x, "│", style);
            Fill(y + i, x + 1, w - 2, style);
            Put(y + i, x + w - 1, "│", style);
        }
        Put(y + h - 1, x, "└" + new string('─', w - 2) + "┘", style);
    }

    public void Flush() => _term.Write(Frame());

    /// <summary>The escape codes that bring the terminal up to date.</summary>
    public string Frame()
    {
        var sb = new StringBuilder(_full ? Rows * Cols * 2 : 256);
        sb.Append("\x1b[?25l");
        if (_full) sb.Append("\x1b[0m\x1b[2J");
        Style? cur = null;
        int cy = -1, cx = -1;
        for (int y = 0; y < Rows; y++)
        {
            bool all = _full || HasUnsure(y);
            bool unsure = false; // the last cell written may have moved the cursor by another width
            for (int x = 0; x < Cols; x++)
            {
                int i = y * Cols + x;
                ref var c = ref _back[i];
                // the bottom-right cell would scroll some terminals
                if (y == Rows - 1 && x == Cols - 1) continue;
                if (!all && c.Same(_front[i])) continue;
                if (c.Ch.Length == 0)
                {
                    // right half of a wide char: drawn with its left half
                    if (x > 0 && _back[i - 1].Ch.Length > 0 && TextWidth.Of(_back[i - 1].Ch) == 2) continue;
                    c.Ch = " ";
                }
                bool wide = TextWidth.Of(c.Ch) == 2;
                if (wide && x + 1 < Cols && y == Rows - 1 && x + 1 == Cols - 1) continue;
                bool sure = Sure(c.Ch);
                if (cy != y || cx != x || (sure && unsure)) MoveTo(sb, y, x);
                if (cur != c.St)
                {
                    AppendSgr(sb, c.St);
                    cur = c.St;
                }
                if (!sure && !unsure)
                {
                    // the terminal may draw these characters narrower: leave nothing old beside them
                    int end = x;
                    while (end < (y == Rows - 1 ? Cols - 1 : Cols) && !Sure(_back[y * Cols + end].Ch)) end++;
                    sb.Append(' ', end - x);
                    MoveTo(sb, y, x);
                }
                unsure = !sure;
                sb.Append(c.Ch);
                _front[i].Pic = null; // the text replaced it
                cy = y;
                cx = x + (wide ? 2 : 1);
                if (wide && x + 1 < Cols)
                {
                    // the right half changed along with the left one
                    _front[i + 1] = _back[i + 1];
                }
            }
        }
        sb.Append("\x1b[0m");
        AppendPictures(sb);
        if (Cursor is { } p)
            sb.Append("\x1b[").Append(p.y + 1).Append(';').Append(p.x + 1).Append("H\x1b[?25h");
        Array.Copy(_back, _front, _back.Length);
        _full = false;
        return sb.ToString();
    }

    static void MoveTo(StringBuilder sb, int y, int x) => sb.Append("\x1b[").Append(y + 1).Append(';').Append(x + 1).Append('H');

    /// <summary>A changed row with a character, now or before, that the terminal may draw in another width.</summary>
    bool HasUnsure(int y)
    {
        bool changed = false, unsure = false;
        for (int i = y * Cols; i < (y + 1) * Cols; i++)
        {
            changed |= !_back[i].Same(_front[i]);
            unsure |= !Sure(_back[i].Ch) || !Sure(_front[i].Ch);
        }
        return changed && unsure;
    }

    /// <summary>
    /// One column wide in every terminal: Latin, Greek, Cyrillic, punctuation, lines and blocks.
    /// Terminals disagree about emoji, symbols and combining marks.
    /// </summary>
    static bool Sure(string ch) =>
        ch.Length == 1 && ch[0] is (< '\u0300' or (>= '\u0370' and < '\u0530') or (>= '\u2010' and < '\u2028') or (>= '\u2500' and < '\u25A0'));

    void AppendSgr(StringBuilder sb, Style s)
    {
        sb.Append("\x1b[0");
        if ((s.Attr & Attr.Bold) != 0) sb.Append(";1");
        if ((s.Attr & Attr.Dim) != 0) sb.Append(";2");
        if ((s.Attr & Attr.Italic) != 0) sb.Append(";3");
        if ((s.Attr & Attr.Underline) != 0) sb.Append(";4");
        if ((s.Attr & Attr.Reverse) != 0) sb.Append(";7");
        AppendColor(sb, s.Fg, fg: true);
        AppendColor(sb, s.Bg, fg: false);
        sb.Append('m');
    }

    void AppendColor(StringBuilder sb, int c, bool fg)
    {
        if (c < 0) return;
        if ((c & Style.RgbFlag) != 0)
        {
            int r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF;
            if (TrueColor) sb.Append(fg ? ";38;2;" : ";48;2;").Append(r).Append(';').Append(g).Append(';').Append(b);
            else sb.Append(fg ? ";38;5;" : ";48;5;").Append(To256(r, g, b));
            return;
        }
        if (c < 8) sb.Append(';').Append((fg ? 30 : 40) + c);
        else if (c < 16) sb.Append(';').Append((fg ? 90 : 100) + c - 8);
        else sb.Append(fg ? ";38;5;" : ";48;5;").Append(c);
    }

    internal static readonly int[] Cube = [0, 95, 135, 175, 215, 255];

    public static int To256(int r, int g, int b)
    {
        static int Idx(int v) => v < 48 ? 0 : v < 115 ? 1 : (v - 35) / 40;
        int ri = Idx(r), gi = Idx(g), bi = Idx(b);
        int cube = 16 + 36 * ri + 6 * gi + bi;
        int grey = (r + g + b) / 3;
        int gIdx = grey > 238 ? 23 : Math.Max(0, (grey - 3) / 10);
        int gv = 8 + 10 * gIdx;
        int dCube = Sq(r - Cube[ri]) + Sq(g - Cube[gi]) + Sq(b - Cube[bi]);
        int dGrey = Sq(r - gv) + Sq(g - gv) + Sq(b - gv);
        return dGrey < dCube ? 232 + gIdx : cube;
        static int Sq(int v) => v * v;
    }
}
