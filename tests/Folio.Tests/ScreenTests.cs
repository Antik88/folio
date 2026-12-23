using System.Text;
using System.Text.RegularExpressions;
using Folio.Text;
using Folio.Tui;

namespace Folio.Tests;

public class ScreenTests
{
    /// <summary>A terminal that may disagree with folio about how wide an emoji is.</summary>
    sealed class FakeTerminal(int rows, int cols, int emojiWidth)
    {
        readonly string[] _cells = Enumerable.Repeat(" ", rows * cols).ToArray();
        int _y, _x;

        public string Row(int y) => string.Concat(_cells[(y * cols)..((y + 1) * cols)]);

        public void Write(string s)
        {
            foreach (Match m in Regex.Matches(s, "\x1b\\[([?0-9;]*)([A-Za-z])|[^\x1b]", RegexOptions.Singleline))
                if (m.Groups[2].Value == "H")
                {
                    var p = m.Groups[1].Value.Split(';');
                    (_y, _x) = (int.Parse(p[0]) - 1, int.Parse(p[1]) - 1);
                }
                else if (m.Groups[2].Value == "J") Array.Fill(_cells, " ");
                else if (m.Groups[2].Value == "K") Array.Fill(_cells, " ", _y * cols, cols);
                else if (!m.Groups[2].Success && !char.IsLowSurrogate(m.Value[0]))
                    for (int i = char.IsHighSurrogate(m.Value[0]) ? emojiWidth : 1; i > 0; i--, _x++)
                        if (_x < cols) _cells[_y * cols + _x] = char.IsHighSurrogate(m.Value[0]) ? "E" : m.Value;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Percentage_is_right_whatever_the_width_of_an_emoji(int emojiWidth)
    {
        var scr = new Screen(new Terminal());
        var term = new FakeTerminal(scr.Rows, scr.Cols, emojiWidth);
        var bad = new List<string>();
        foreach (var line in new[] { "\U0001F4A1 tip", "plain", "\U0001F4A1\U0001F41B two" })
            foreach (var redraw in new[] { true, false })
                foreach (var next in new[] { "plain", "\U0001F4A1 tip" })
                    foreach (var (from, to) in new[] { ("8%", "100%"), ("100%", "98%"), ("100%", "8%"), ("98%", "100%") })
                    {
                        if (redraw) scr.Invalidate();
                        foreach (var (text, pct) in new[] { (line, from), (next, to) })
                        {
                            scr.Clear();
                            scr.Put(0, 4, text);
                            scr.Put(0, scr.Cols - pct.Length, pct);
                            term.Write(scr.Frame());
                            var shown = term.Row(0)[20..].Trim();
                            if (shown != pct) bad.Add($"{pct} shows as {shown}");
                        }
                    }
        Assert.Empty(bad.Distinct());
    }
}
