using System.Text;
using System.Text.RegularExpressions;
using Folio.Text;

namespace Folio.Reading;

/// <summary>One search result; a phrase that wraps has a part on each line it touches.</summary>
public sealed record SearchHit(IReadOnlyList<(int Row, int Col, int Len)> Parts)
{
    public int Row => Parts[0].Row;
}

public static class TextSearch
{
    /// <summary>All matches in reading order. Wrapped lines of a paragraph are searched as one text.</summary>
    public static List<SearchHit> FindAll(IReadOnlyList<Line> lines, Regex regex)
    {
        var hits = new List<SearchHit>();
        var text = new StringBuilder();
        var segs = new List<(int start, int row, int col, int len)>(); // where each line sits in the joined text
        for (int r = 0; r < lines.Count;)
        {
            var kind = lines[r].Kind;
            text.Clear();
            segs.Clear();
            bool joined = false; // the previous line ended inside a word
            do
            {
                var s = lines[r].Text;
                bool goesOn = lines[r].Continues;
                int lead = goesOn ? Layout.CodePad : s.Length - s.TrimStart(' ').Length; // indentation is not part of the text
                bool split = s.EndsWith(Layout.SoftBreak, StringComparison.Ordinal);
                int len = s.Length - lead - (split ? 2 : 0); // the dash of a split word is not text either
                if (text.Length > 0 && !joined && !goesOn && !SplitAtHyphen(text, s, lead)) text.Append(' ');
                segs.Add((text.Length, r, lead, len));
                text.Append(s, lead, len);
                joined = split;
                r++;
            }
            while (r < lines.Count && lines[r].Kind == kind && kind is LineKind.Text or LineKind.Heading);

            try
            {
                foreach (Match m in regex.Matches(text.ToString()))
                {
                    var parts = new List<(int, int, int)>();
                    foreach (var (start, row, col, len) in segs)
                    {
                        int from = Math.Max(m.Index, start), to = Math.Min(m.Index + m.Length, start + len);
                        if (to > from) parts.Add((row, col + from - start, to - from));
                    }
                    if (parts.Count > 0) hits.Add(new SearchHit(parts));
                }
            }
            catch (RegexMatchTimeoutException) { break; }
        }
        return hits;
    }

    /// <summary>Layout splits "well-known" after the hyphen: join such lines without a space.</summary>
    static bool SplitAtHyphen(StringBuilder text, string next, int lead) =>
        text.Length > 1 && text[^1] is '-' or '\u2010' && char.IsLetterOrDigit(text[^2])
        && lead < next.Length && char.IsLetterOrDigit(next[lead]);
}
