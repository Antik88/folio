using System.Globalization;
using System.Text;

namespace Folio.Text;

/// <summary>Display width of text in terminal columns (wide CJK = 2, combining = 0).</summary>
public static class TextWidth
{
    public static int Of(Rune r)
    {
        int c = r.Value;
        if (c < 0x20 || (c >= 0x7F && c < 0xA0)) return 0;
        if (c == Layout.SoftHyphen) return 0;
        if (c < 0x300) return 1;
        var cat = Rune.GetUnicodeCategory(r);
        if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            return 0;
        if (c == 0x200B) return 0;
        return IsWide(c) ? 2 : 1;
    }

    static bool IsWide(int c) =>
        (c >= 0x1100 && c <= 0x115F) ||
        (c >= 0x231A && c <= 0x231B) ||
        (c >= 0x2329 && c <= 0x232A) ||
        (c >= 0x23E9 && c <= 0x23EC) ||
        (c >= 0x25FD && c <= 0x25FE) ||
        (c >= 0x2614 && c <= 0x2615) ||
        (c >= 0x2648 && c <= 0x2653) ||
        (c >= 0x26AA && c <= 0x26AB) ||
        (c >= 0x26BD && c <= 0x26BE) ||
        (c >= 0x2E80 && c <= 0x303E) ||
        (c >= 0x3041 && c <= 0x33FF) ||
        (c >= 0x3400 && c <= 0x4DBF) ||
        (c >= 0x4E00 && c <= 0x9FFF) ||
        (c >= 0xA000 && c <= 0xA4CF) ||
        (c >= 0xA960 && c <= 0xA97F) ||
        (c >= 0xAC00 && c <= 0xD7A3) ||
        (c >= 0xF900 && c <= 0xFAFF) ||
        (c >= 0xFE10 && c <= 0xFE19) ||
        (c >= 0xFE30 && c <= 0xFE6F) ||
        (c >= 0xFF00 && c <= 0xFF60) ||
        (c >= 0xFFE0 && c <= 0xFFE6) ||
        (c >= 0x1F300 && c <= 0x1F64F) ||
        (c >= 0x1F900 && c <= 0x1F9FF) ||
        (c >= 0x1F680 && c <= 0x1F6FF) ||
        (c >= 0x20000 && c <= 0x3FFFD);

    public static int Of(string s)
    {
        int w = 0;
        foreach (var r in s.EnumerateRunes()) w += Of(r);
        return w;
    }

    public static int Of(char ch) => char.IsSurrogate(ch) ? 1 : Of(new Rune(ch));

    /// <summary>Cut <paramref name="s"/> to <paramref name="width"/> columns (with an ellipsis), optionally pad.</summary>
    public static string Fit(string s, int width, bool pad = true)
    {
        if (width <= 0) return "";
        int sw = Of(s);
        if (sw <= width) return pad ? s + new string(' ', width - sw) : s;
        var sb = new StringBuilder();
        int w = 0;
        foreach (var r in s.EnumerateRunes())
        {
            int rw = Of(r);
            if (w + rw > width - 1) break;
            sb.Append(r.ToString());
            w += rw;
        }
        sb.Append('…');
        w += 1;
        if (pad && w < width) sb.Append(' ', width - w);
        return sb.ToString();
    }

    public static string PadLeft(string s, int width)
    {
        int w = Of(s);
        return w >= width ? s : new string(' ', width - w) + s;
    }

    public static string Center(string s, int width)
    {
        int w = Of(s);
        if (w >= width) return s;
        // Python's str.center puts the extra space on the right
        int left = (width - w) / 2;
        return new string(' ', left) + s + new string(' ', width - w - left);
    }

    /// <summary>Simple word wrap by display width (for UI text, not book text).</summary>
    public static List<string> Wrap(string text, int width, bool breakLong = true)
    {
        var lines = new List<string>();
        if (width < 1) width = 1;
        var line = new StringBuilder();
        int lw = 0;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int ww = Of(word);
            if (lw > 0 && lw + 1 + ww > width)
            {
                lines.Add(line.ToString());
                line.Clear();
                lw = 0;
            }
            if (ww > width && breakLong)
            {
                foreach (var r in word.EnumerateRunes())
                {
                    int rw = Of(r);
                    if (lw + rw > width && lw > 0)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                        lw = 0;
                    }
                    line.Append(r.ToString());
                    lw += rw;
                }
                continue;
            }
            if (lw > 0) { line.Append(' '); lw++; }
            line.Append(word);
            lw += ww;
        }
        if (line.Length > 0) lines.Add(line.ToString());
        return lines;
    }
}
