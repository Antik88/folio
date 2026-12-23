using Folio.Data;
using Folio.Text;

namespace Folio.Tui;

public static class Prompt
{
    /// <summary>
    /// One-line editor on the bottom row. Returns the text on Accept, null on Cancel
    /// (or DeleteChar on an empty line when <paramref name="backspaceCancels"/>).
    /// <paramref name="redraw"/> paints the screen behind the prompt (called on every change).
    /// </summary>
    public static string? Read(Terminal term, Screen scr, Keymap keys, string prefix, Action redraw, string initial = "",
        Action<string>? onChange = null, Style prefixStyle = default, Style textStyle = default, bool backspaceCancels = true)
    {
        var text = initial;
        while (true)
        {
            redraw();
            int row = scr.Rows - 1;
            scr.Fill(row, 0, scr.Cols, textStyle);
            string shown = text;
            int room = scr.Cols - TextWidth.Of(prefix) - 2;
            if (TextWidth.Of(shown) > room && room > 1)
            {
                // keep the end of a long line in view
                var runes = shown.EnumerateRunes().ToList();
                int w = 1, i = runes.Count;
                while (i > 0 && w + TextWidth.Of(runes[i - 1]) <= room) w += TextWidth.Of(runes[--i]);
                shown = "…" + string.Concat(runes.Skip(i).Select(r => r.ToString()));
            }
            int x = scr.Put(row, 0, prefix, prefixStyle);
            x = scr.Put(row, x, shown, textStyle);
            scr.Cursor = (row, Math.Min(scr.Cols - 1, x));
            scr.Flush();
            scr.Cursor = null;

            var k = term.ReadKey();
            if (k == Key.Resize)
            {
                scr.Resize();
                continue;
            }
            var action = keys.ActionOf(k);
            if (action == "Accept") return text;
            if (action == "Cancel") return null;
            if (action == "DeleteChar")
            {
                if (text.Length == 0)
                {
                    if (backspaceCancels) return null;
                    continue;
                }
                text = text[..^(text.Length >= 2 && char.IsLowSurrogate(text[^1]) ? 2 : 1)];
            }
            else if (action == "DeleteAll") text = "";
            else if (action == "DeleteWord")
            {
                text = text.TrimEnd();
                int sp = text.LastIndexOf(' ');
                text = sp >= 0 ? text[..(sp + 1)] : "";
            }
            else if (k.IsText) text += k.Char;
            else continue;
            onChange?.Invoke(text);
        }
    }
}
