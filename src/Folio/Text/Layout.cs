using System.Text;

namespace Folio.Text;

public enum LineKind : byte { Text, Heading, Image, Blank, Decoration }

public sealed class Line
{
    public static readonly Line Empty = new("", null, LineKind.Blank);

    public readonly string Text;
    public readonly TextStyle[]? Styles; // per UTF-16 char of Text
    public readonly LineKind Kind;
    public string? ImageSrc;
    public (int Cols, int Rows) ImageCells; // (0, 0): only the placeholder text
    public int ImageRow; // which row of the image this line is
    public int MarkerLetters; // letters of a list marker: not book text, so not progress
    public bool Code; // part of a code panel
    public bool Continues; // the previous line of code was too long and goes on here
    public bool SplitsWord; // the last word goes on in the next line
    public int Paragraph; // number in the chapter; the lines of a verse are one paragraph
    public int Chapter; // chapter it came from (matters when chapters are joined)

    public Line(string text, TextStyle[]? styles, LineKind kind)
    {
        Text = text;
        Styles = styles;
        Kind = kind;
    }

    public int Letters => Kind is LineKind.Image or LineKind.Decoration or LineKind.Blank ? 0 : Document.CountLetters(Text) - MarkerLetters;

    public TextStyle StyleAt(int i) =>
        Kind == LineKind.Heading || Kind == LineKind.Image ? TextStyle.Bold | (Styles != null && i < Styles.Length ? Styles[i] : 0)
        : Styles != null && i < Styles.Length ? Styles[i] : TextStyle.None;

    public override string ToString() => Text;
}

/// <summary>A chapter wrapped to a text width.</summary>
public sealed class Layout
{
    /// <summary>Invisible in the text; marks where a word may be split.</summary>
    public const char SoftHyphen = '\u00AD';
    /// <summary>End of a line whose last word was split at a soft hyphen. The second char is not drawn.</summary>
    public const string SoftBreak = "-\u00AD";
    /// <summary>Columns left and right of the code inside its panel.</summary>
    public const int CodePad = 3;
    public const string RuleText = "────────";

    public readonly List<Line> Lines = new();
    /// <summary>anchor id → row.</summary>
    public readonly Dictionary<string, int> Anchors = new(StringComparer.Ordinal);
    public int Width { get; private set; }

    public int Count => Lines.Count;

    public static Layout Build(Document doc, int width, int chapter = 0, Data.ReaderSettings? set = null, Func<string, (int Cols, int Rows)>? imageCells = null)
    {
        set ??= new();
        var lay = new Layout { Width = width };
        var blockRow = new int[doc.Blocks.Count + 1];
        int paragraph = 0;
        bool lastBlank = true; // no blank line at the very top

        void Add(Line l)
        {
            l.Chapter = chapter;
            l.Paragraph = paragraph;
            if (l.Kind == LineKind.Blank)
            {
                if (lastBlank) return;
                lastBlank = true;
            }
            else lastBlank = false;
            lay.Lines.Add(l);
        }

        for (int bi = 0; bi < doc.Blocks.Count; bi++)
        {
            var b = doc.Blocks[bi];
            blockRow[bi] = lay.Lines.Count;
            switch (b.Kind)
            {
                case BlockKind.Blank:
                    // explicit spacer: always shows, even after another blank line
                    lastBlank = false;
                    Add(new Line("", null, LineKind.Blank));
                    break;
                case BlockKind.Rule:
                    Add(new Line(TextWidth.Center(RuleText, width), null, LineKind.Decoration));
                    break;
                case BlockKind.Image:
                {
                    var text = TextWidth.Center(TextWidth.Fit(b.Text, width, pad: false), width);
                    var cells = imageCells?.Invoke(b.ImageSrc!) ?? default;
                    for (int r = 0; r < Math.Max(1, cells.Rows); r++)
                        Add(new Line(r == 0 ? text : "", null, LineKind.Image) { ImageSrc = b.ImageSrc, ImageCells = cells, ImageRow = r });
                    break;
                }
                case BlockKind.Heading:
                    foreach (var (text, styles, splits) in Wrap(b.Text, b.Styles, width, "", ""))
                    {
                        int pad = set.HeadingAlign == Data.HeadingAlign.Left ? 0 : Math.Max(0, (width - TextWidth.Of(text)) / 2);
                        Add(new Line(new string(' ', pad) + text, Shift(styles, pad, text.Length), LineKind.Heading) { SplitsWord = splits });
                    }
                    break;
                case BlockKind.Pre:
                {
                    Add(new Line("", null, LineKind.Decoration) { Code = true });
                    foreach (var raw in SplitLines(b.Text, b.Styles))
                    {
                        bool more = false;
                        foreach (var (text, styles) in HardWrap(raw.text, raw.styles, Math.Max(10, width - 2 * CodePad)))
                        {
                            Add(new Line(new string(' ', CodePad) + text, Shift(styles, CodePad, text.Length), LineKind.Text) { Code = true, Continues = more });
                            more = true;
                        }
                    }
                    Add(new Line("", null, LineKind.Decoration) { Code = true });
                    break;
                }
                default:
                {
                    string first = "", rest = "";
                    int depth = Math.Min(b.Depth, Math.Max(0, (width - 20) / 3));
                    if (b.Kind == BlockKind.Indent)
                        first = rest = new string(' ', 3 * (depth + 1));
                    else if (b.Kind == BlockKind.Bullet)
                    {
                        first = new string(' ', 3 * depth) + b.Prefix;
                        rest = new string(' ', first.Length);
                    }
                    else first = new string(' ', Math.Clamp(set.ParagraphIndent, 0, width / 4));
                    int markerLetters = Document.CountLetters(first);
                    foreach (var (text, styles, splits) in Wrap(b.Text, b.Styles, width, first, rest))
                    {
                        Add(new Line(text, styles, LineKind.Text) { MarkerLetters = markerLetters, SplitsWord = splits });
                        markerLetters = 0;
                    }
                    break;
                }
            }
            bool tight = !set.ParagraphGap && b.Kind == BlockKind.Para && bi + 1 < doc.Blocks.Count && doc.Blocks[bi + 1].Kind == BlockKind.Para;
            if (b.GapAfter && !tight) Add(Line.Empty);
            if (b.GapAfter) paragraph++;
        }
        blockRow[doc.Blocks.Count] = lay.Lines.Count;

        // chapter suffix, like epy
        if (lay.Lines.Count > 0 && lay.Lines[^1].Kind != LineKind.Blank) Add(Line.Empty);
        Add(new Line(TextWidth.Center(TextWidth.Fit(set.ChapterEnd ?? "", width, pad: false), width), null, LineKind.Decoration));

        foreach (var (id, bi) in doc.Anchors)
            lay.Anchors[id] = Math.Min(blockRow[Math.Min(bi, doc.Blocks.Count)], lay.Lines.Count - 1);
        return lay;
    }

    static TextStyle[]? Shift(TextStyle[]? styles, int by, int len)
    {
        if (styles == null || by == 0) return styles;
        var r = new TextStyle[by + len];
        Array.Copy(styles, 0, r, by, Math.Min(len, styles.Length));
        return r;
    }

    static IEnumerable<(string text, TextStyle[]? styles)> SplitLines(string text, TextStyle[]? styles)
    {
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] == '\n')
            {
                yield return (text[start..i], styles == null ? null : styles[start..i]);
                start = i + 1;
            }
        }
    }

    static IEnumerable<(string, TextStyle[]?)> HardWrap(string text, TextStyle[]? styles, int width)
    {
        if (text.Length == 0) { yield return ("", null); yield break; }
        int start = 0, w = 0, i = 0;
        while (i < text.Length)
        {
            int cw = RuneAt(text, i, text.Length, out int len);
            if (w + cw > width && i > start)
            {
                yield return (text[start..i], styles?[start..i]);
                start = i;
                w = 0;
            }
            w += cw;
            i += len;
        }
        yield return (text[start..], styles?[start..]);
    }

    /// <summary>
    /// Greedy word wrap by display width. Styles travel with the characters;
    /// line-break spaces are dropped. Long words are split (after a hyphen when possible).
    /// </summary>
    public static List<(string text, TextStyle[]? styles, bool splitsWord)> Wrap(string text, TextStyle[]? styles, int width, string firstPrefix, string restPrefix)
    {
        var result = new List<(string, TextStyle[]?, bool)>();
        var line = new StringBuilder();
        var lstyles = new List<TextStyle>();
        int lw = 0;
        string prefix = firstPrefix;

        void StartLine()
        {
            line.Clear();
            lstyles.Clear();
            line.Append(prefix);
            for (int k = 0; k < prefix.Length; k++) lstyles.Add(TextStyle.None);
            lw = TextWidth.Of(prefix);
        }

        void Emit(bool splitsWord = false)
        {
            string s = line.ToString().TrimEnd(' ');
            result.Add((s, styles == null ? null : lstyles.GetRange(0, s.Length).ToArray(), splitsWord));
            prefix = restPrefix;
            StartLine();
        }

        void Append(int from, int to)
        {
            for (int k = from; k < to; k++)
            {
                if (text[k] == SoftHyphen) continue;
                line.Append(text[k]);
                lstyles.Add(styles != null && k < styles.Length ? styles[k] : TextStyle.None);
            }
        }

        // the first part of a split word; a used soft hyphen becomes visible
        void AppendCut(int from, int cut)
        {
            Append(from, cut);
            if (text[cut - 1] != SoftHyphen) return;
            line.Append(SoftBreak);
            var st = styles != null && cut - 1 < styles.Length ? styles[cut - 1] : TextStyle.None;
            lstyles.Add(st);
            lstyles.Add(st);
        }

        StartLine();
        bool lineHasWord = false;
        int i = 0;
        while (i < text.Length)
        {
            // next word [ws, we) and the space before it [i, ws)
            int ws = i;
            while (ws < text.Length && text[ws] == ' ') ws++;
            if (ws >= text.Length) break;
            int we = ws;
            while (we < text.Length && text[we] != ' ') we++;

            int wordW = SpanWidth(text, ws, we);
            int spaceW = lineHasWord ? 1 : 0;
            int avail = width - lw;

            if (wordW + spaceW <= avail)
            {
                if (lineHasWord) Append(ws - 1, ws); // keep the space's style
                Append(ws, we);
                lw += wordW + spaceW;
                lineHasWord = true;
                i = we;
                continue;
            }

            // does not fit: try splitting after a hyphen on this line
            if (lineHasWord)
            {
                int cut = HyphenCut(text, ws, we, avail - 1);
                if (cut > ws)
                {
                    Append(ws - 1, ws);
                    AppendCut(ws, cut);
                    Emit(splitsWord: true);
                    lineHasWord = false;
                    i = cut;
                    goto restOfWord; // the rest of the word goes on the fresh line
                }
                Emit();
                lineHasWord = false;
            }
            i = ws;

        restOfWord:
            // word on an empty line: if still too long, break it hard (prefer hyphen)
            {
                int start = i;
                int end = we;
                while (start < end)
                {
                    int room = width - lw;
                    int w = SpanWidth(text, start, end);
                    if (w <= room)
                    {
                        Append(start, end);
                        lw += w;
                        lineHasWord = true;
                        start = end;
                        break;
                    }
                    int cut = HyphenCut(text, start, end, room);
                    if (cut <= start) cut = CutAt(text, start, end, Math.Max(1, room));
                    AppendCut(start, cut);
                    Emit(splitsWord: true);
                    lineHasWord = false;
                    start = cut;
                }
                i = end;
            }
        }
        if (lineHasWord || result.Count == 0) Emit();
        return result;
    }

    /// <summary>Display width of the char (or surrogate pair) at <paramref name="i"/>.</summary>
    static int RuneAt(string s, int i, int end, out int len)
    {
        char c = s[i];
        if (char.IsHighSurrogate(c) && i + 1 < end && char.IsLowSurrogate(s[i + 1]))
        {
            len = 2;
            return TextWidth.Of(new Rune(c, s[i + 1]));
        }
        len = 1;
        return char.IsSurrogate(c) ? 1 : TextWidth.Of(new Rune(c));
    }

    static int SpanWidth(string s, int from, int to)
    {
        int w = 0;
        for (int i = from; i < to;)
        {
            w += RuneAt(s, i, to, out int len);
            i += len;
        }
        return w;
    }

    /// <summary>Index just after the last hyphen in [from, to) whose prefix fits in <paramref name="room"/> columns.</summary>
    static int HyphenCut(string s, int from, int to, int room)
    {
        int best = -1;
        int w = 0;
        for (int i = from; i < to - 1; i++)
        {
            w += char.IsLowSurrogate(s[i]) ? 0 : char.IsHighSurrogate(s[i]) ? 1 : TextWidth.Of(new Rune(s[i]));
            if (w > room) break;
            // a hyphen between letters, as textwrap's break_on_hyphens
            if ((s[i] == '-' || s[i] == '\u2010') && i > from && char.IsLetterOrDigit(s[i - 1]) && char.IsLetterOrDigit(s[i + 1]))
                best = i + 1;
            // a soft hyphen needs room for the "-" it turns into
            else if (s[i] == SoftHyphen && i > from && w < room) best = i + 1;
        }
        return best;
    }

    static int CutAt(string s, int from, int to, int room)
    {
        int w = 0;
        int i = from;
        while (i < to)
        {
            int cw = RuneAt(s, i, to, out int len);
            if (w + cw > room && i > from) break;
            w += cw;
            i += len;
        }
        // no dash here: there is no room for one
        while (i > from + 1 && i < to && s[i - 1] == SoftHyphen) i--;
        return i;
    }
}
