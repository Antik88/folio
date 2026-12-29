using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Folio.Formats;

/// <summary>TXT → HTML: finds the paragraphs, the headings, the tables and the code.</summary>
public static class PlainText
{
    public static string ToHtml(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Replace('\f', '\n').Replace('\u00A0', ' ').Replace("\u200B", "").Split('\n');
        for (int i = 0; i < lines.Length; i++) lines[i] = ExpandTabs(lines[i]).TrimEnd();
        var full = lines.Where(l => l.Length > 0).Select(l => l.Length).Order().ToList();
        if (full.Count == 0) return "";
        // three kinds of files: each line is a paragraph, lines cut at a fixed width, or short lines (notes, verse)
        bool lineIsParagraph = full.Where(n => n > 100).Sum() > full.Sum() / 2;
        bool wrapped = !lineIsParagraph && full[full.Count / 2] > 50;
        var keep = Aligned(lines);
        var goesOn = Broken(lines, keep, wrapped);
        HashSet<string>? words = null;

        var sb = new StringBuilder();
        string? open = null;
        void Close()
        {
            if (open != null) sb.Append($"</{open}>\n");
            open = null;
        }
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0)
            {
                int next = Array.FindIndex(lines, i, l => l.Length > 0);
                if (next < 0 || !goesOn[next]) Close();
                continue;
            }
            if (keep[i])
            {
                if (open != "pre") { Close(); sb.Append("<pre>"); open = "pre"; }
                else sb.Append('\n');
                sb.Append(WebUtility.HtmlEncode(line));
                continue;
            }
            if (open == "pre") Close();
            var trimmed = line.TrimStart();
            bool alone = (i == 0 || lines[i - 1].Length == 0) && (i == lines.Length - 1 || lines[i + 1].Length == 0);
            if (!goesOn[i] && trimmed.Length < 80 && (alone || lineIsParagraph) && ChapterLine.IsMatch(trimmed))
            {
                Close();
                sb.Append("<h2>").Append(WebUtility.HtmlEncode(trimmed)).Append("</h2>\n");
                continue;
            }
            // in cut text only the first line of a paragraph may be indented
            bool indented = trimmed.Length < line.Length && i > 0 && lines[i - 1].Length > 0 && !char.IsWhiteSpace(lines[i - 1][0]);
            if (!goesOn[i] && (lineIsParagraph || (wrapped && (indented || ListItem.IsMatch(trimmed))))) Close();
            if (open == null) sb.Append("<p>");
            else if (!goesOn[i] && !wrapped) sb.Append("<br/>\n");
            else if (sb.Length > 1 && sb[^1] is '-' or '\u00AD' && char.IsLetter(sb[^2]) && char.IsLower(trimmed[0]))
            {
                // "ca-" + "lm" is one word, "well-" + "known" keeps its hyphen
                words ??= Word.Matches(text).Select(m => m.Value.ToLowerInvariant()).ToHashSet();
                int from = sb.Length - 1;
                while (from > 0 && char.IsLetter(sb[from - 1])) from--;
                var whole = sb.ToString(from, sb.Length - 1 - from) + Word.Match(trimmed).Value;
                if (goesOn[i] || sb[^1] == '\u00AD' || words.Contains(whole.ToLowerInvariant())) sb.Length--;
            }
            else sb.Append('\n');
            open = "p";
            // short lines keep their columns
            if (!lineIsParagraph && !wrapped && !goesOn[i]) trimmed = trimmed.Replace("  ", "\u00A0\u00A0");
            sb.Append(WebUtility.HtmlEncode(trimmed));
        }
        Close();
        return sb.ToString();
    }

    static string ExpandTabs(string line)
    {
        for (int tab; (tab = line.IndexOf('\t')) >= 0;) line = line[..tab] + new string(' ', 8 - tab % 8) + line[(tab + 1)..];
        return line;
    }

    /// <summary>The runs of lines that are not empty.</summary>
    static IEnumerable<(int From, int To)> Blocks(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            int from = i;
            while (i < lines.Length && lines[i].Length > 0) i++;
            yield return (from, i);
        }
    }

    /// <summary>Lines whose spaces have a meaning: code, and tables, which have the same empty columns in each line.</summary>
    static bool[] Aligned(string[] lines)
    {
        var keep = new bool[lines.Length];
        foreach (var (from, to) in Blocks(lines))
        {
            if (to - from >= 3 && 2 * lines[from..to].Count(l => l[^1] is '{' or '}' or ';') >= to - from && lines[from..to].Any(l => l[^1] is '{' or '}'))
            {
                Array.Fill(keep, true, from, to - from);
                continue;
            }
            for (int i = from; i < to; i++)
            {
                int end = i, gaps = 0;
                for (int n; end < to && (n = Gaps(lines.AsSpan(i, end + 1 - i), end - i < 3 ? 2 : 1)) > 0; end++) gaps = n;
                // two lines can have one gap at the same place by accident
                if (end - i < 2 || (end - i == 2 && gaps < 2)) continue;
                Array.Fill(keep, true, i, end - i);
                i = end - 1;
            }
        }
        return keep;
    }

    /// <summary>How many strips of spaces go through all the lines, with text on both sides in most of them.</summary>
    static int Gaps(ReadOnlySpan<string> lines, int least)
    {
        int width = 0, count = 0, run = 0;
        foreach (var l in lines) width = Math.Max(width, l.Length);
        if (width > 250) return 0;
        for (int x = 0; x < width; x++)
        {
            bool empty = true;
            foreach (var l in lines) empty &= x >= l.Length || l[x] == ' ';
            if (empty) { run++; continue; }
            if (run >= least)
            {
                int both = 0;
                foreach (var l in lines) if (l.Length > x && l.AsSpan(0, x).ContainsAnyExcept(' ')) both++;
                if (both * 3 >= lines.Length * 2) count++;
            }
            run = 0;
        }
        return count;
    }

    /// <summary>Lines that go on with the sentence of the line before, in text that was broken at random places.</summary>
    static bool[] Broken(string[] lines, bool[] keep, bool wrapped)
    {
        var goesOn = new bool[lines.Length];
        bool Ends(string l) => ".!?:;…\"”»".Contains(l[^1]);
        bool Continues(string a, string b) => !Ends(a) && char.IsLower(b.TrimStart()[0]) && !ChapterLine.IsMatch(a.TrimStart());
        var blocks = Blocks(lines).Where(b => !keep[b.From] && !keep[b.To - 1]).ToList();
        foreach (var (from, to) in blocks)
        {
            if (wrapped || to - from < 3) continue;
            int lower = 0;
            bool prose = false; // verse has no sentence that starts in the middle of a line, and no split words
            for (int i = from; i < to; i++)
            {
                prose |= SentenceInside.IsMatch(lines[i]);
                if (i == from || !Continues(lines[i - 1], lines[i])) continue;
                lower++;
                prose |= lines[i - 1][^1] == '-';
            }
            if (!prose || 2 * lower < to - from - 1) continue;
            for (int i = from + 1; i < to; i++)
                goesOn[i] = !keep[i] && !keep[i - 1] && !ListItem.IsMatch(lines[i].TrimStart()) && !(Ends(lines[i - 1]) && lines[i][0] == ' ');
        }
        // an empty line in the middle of a sentence: only if the pieces give a complete sentence at the end
        for (int first = 0, last; first < blocks.Count; first = last + 1)
        {
            for (last = first; last + 1 < blocks.Count && Pieces(blocks[last], blocks[last + 1]); last++) { }
            var end = lines[blocks[last].To - 1];
            if (last == first || !Ends(end)) continue;
            if (last - first == 1 && lines[blocks[first].To - 1][^1] is not (',' or '-')) continue;
            for (int i = first + 1; i <= last; i++) goesOn[blocks[i].From] = true;
        }
        return goesOn;

        bool Pieces((int From, int To) a, (int From, int To) b)
        {
            string x = lines[a.To - 1], y = lines[b.From];
            return (a.To - a.From == 1 || b.To - b.From == 1) && Continues(x, y) && y[0] != ' ' && x.TrimStart().Contains(' ') && y.Contains(' ');
        }
    }

    static readonly Regex ListItem = new(@"^([-*•]|\d{1,3}[.)])\s+\S");
    static readonly Regex SentenceInside = new(@"\p{Ll}[.!?]\s+\p{Lu}");
    static readonly Regex Word = new(@"\p{L}+");
    static readonly Regex ChapterLine = new(@"^(((chapter|part|book|kapitel|teil|глава|часть|книга|раздзел|частка|кніга)\s+([\dIVXLC]+|\p{L}+)\b)|(prologue|epilogue|prolog|epilog|vorwort|nachwort|пролог|эпилог|предисловие|послесловие|пралог|эпілог|прадмова)\.?$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
