using System.Globalization;
using Folio.Text;
using Folio.Tui;

namespace Folio.Reading;

/// <summary>Bold word starts, and the focus mode: only the current paragraph has the full colour.</summary>
public static class ReadingModes
{
    /// <summary>Which characters are the start of a word: about 40 % of it. Null when the text has no bold starts.</summary>
    /// <param name="wordGoesOn">The line starts with the rest of a split word.</param>
    public static bool[]? BoldStarts(Line line, bool wordGoesOn = false)
    {
        if (line.Kind != LineKind.Text || line.Code) return null;
        var text = line.Text;
        var bold = new bool[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            if (!InWord(text, i)) continue;
            int start = i, letters = 0;
            bool spaces = true;
            for (; i < text.Length && InWord(text, i); i++)
            {
                if (!IsMark(text[i])) letters++;
                spaces &= HasSpaces(text[i]) && (line.StyleAt(i) & TextStyle.Code) == 0;
            }
            bool rest = wordGoesOn;
            wordGoesOn = false;
            if (rest || !spaces) continue;
            int left = (letters * 2 + 4) / 5;
            for (int k = start; k < i && (left > 0 || IsMark(text[k])); k++) // a mark has the style of its letter
            {
                bold[k] = true;
                if (!IsMark(text[k])) left--;
            }
        }
        return bold;
    }

    static bool InWord(string s, int i) => char.IsLetterOrDigit(s[i]) || IsMark(s[i]) || char.IsSurrogate(s[i])
        || s[i] is '\'' or '’' && i > 0 && i + 1 < s.Length && char.IsLetter(s[i - 1]) && char.IsLetter(s[i + 1]);

    static bool IsMark(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    /// <summary>False for scripts without spaces between words (Chinese, Japanese, Thai...), and for emoji.</summary>
    static bool HasSpaces(char c) => c is not (>= '\u0E00' and < '\u1100' or >= '\u1780' and < '\u1800' or >= '\u2E80' and < '\uAC00' or >= '\uD800');

    /// <summary>The colour of the paragraphs that are not in focus.</summary>
    public static int Dim(int foreground, int background)
    {
        if (foreground < 0 || background < 0) return 8; // the colours of the terminal are not known; gray is readable on both
        var (r, g, b) = Style.ToRgb(foreground);
        var (r2, g2, b2) = Style.ToRgb(background);
        return Style.Rgb((r * 2 + r2 * 3) / 5, (g * 2 + g2 * 3) / 5, (b * 2 + b2 * 3) / 5);
    }

    public static bool SameParagraph(Line a, Line b) => a.Paragraph == b.Paragraph && a.Chapter == b.Chapter;

    static bool CanFocus(Line l) => l.Code || l.Kind is not (LineKind.Blank or LineKind.Decoration);

    /// <summary>The first row with text on the page, or its top row.</summary>
    public static int FirstFocus(List<Line> lines, int top, int page)
    {
        for (int i = top; i < Math.Min(lines.Count, top + page); i++)
            if (CanFocus(lines[i])) return i;
        return top;
    }

    /// <summary>
    /// Go to the next or previous paragraph, and move the page only if the paragraph is not completely on it.
    /// A paragraph that is longer than the page takes several steps. Null at the end of the text.
    /// </summary>
    public static (int Top, int Focus)? Move(List<Line> lines, int top, int focus, int page, bool down)
    {
        bool Same(int i) => i >= 0 && i < lines.Count && CanFocus(lines[i]) && SameParagraph(lines[i], lines[focus]);
        int step = down ? 1 : -1, lastTop = Math.Max(top, lines.Count - page);
        int edge = focus;
        while (Same(edge + step)) edge += step;
        if (down && edge >= top + page) return (Math.Min(top + page, lastTop), Math.Min(top + page, edge));
        if (!down && edge < top) return (Math.Max(edge, top - page), Math.Max(edge, top - page));

        int next = edge + step;
        while (next >= 0 && next < lines.Count && !CanFocus(lines[next])) next += step;
        if (next < 0 || next >= lines.Count) return null;
        focus = edge = next;
        while (Same(edge + step)) edge += step;
        if (down) return (edge < top + page ? top : Math.Min(next, lastTop), next);
        if (edge >= top) return (top, edge);
        int up = Math.Max(0, next - page + 1); // the paragraph ends at the bottom of the page
        return (Math.Min(top, up), Math.Max(edge, up));
    }
}
