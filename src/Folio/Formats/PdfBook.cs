using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Logging;
using UglyToad.PdfPig.Outline;

namespace Folio.Formats;

/// <summary>
/// PDF: a PDF has only letters at positions, so the paragraphs, headings and columns are a good guess.
/// Pages are read when their chapter is needed, because this takes time in a long book.
/// </summary>
public sealed partial class PdfBook : HtmlEbook
{
    const int PagesPerChapter = 20, LongChapter = 50;

    readonly PdfDocument _pdf; // not thread-safe: lock it
    readonly MissingFonts _missing = new();
    readonly List<int> _starts = [1];

    public PdfBook(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        _pdf = OpenPdf(Path, _missing);
        Meta = MetaOf(_pdf);

        var nodes = new List<DocumentBookmarkNode>();
        try
        {
            if (_pdf.TryGetBookmarks(out var marks))
                nodes = marks.GetNodes().OfType<DocumentBookmarkNode>().Where(n => n.PageNumber >= 1 && n.PageNumber <= _pdf.NumberOfPages).ToList();
        }
        catch (Exception) { } // a broken outline must not lock the book
        // chapters start at the highest level of the outline that has more than one entry
        var level = nodes.GroupBy(n => n.Level).OrderBy(g => g.Key).FirstOrDefault(g => g.Count() > 1);
        _starts = _starts.Concat(level?.Select(n => n.PageNumber) ?? []).Distinct().Order().ToList();
        for (int i = 0; i < _starts.Count; i++)
        {
            int next = i + 1 < _starts.Count ? _starts[i + 1] : _pdf.NumberOfPages + 1;
            if (next - _starts[i] > (nodes.Count > 0 ? LongChapter : PagesPerChapter)) _starts.Insert(i + 1, _starts[i] + PagesPerChapter);
        }
        Toc = nodes.Count > 0
            ? nodes.Select(n => new TocEntry(new string(' ', 2 * n.Level) + n.Title.Trim(), _starts.FindLastIndex(s => s <= n.PageNumber), $"page-{n.PageNumber}")).ToList()
            : _starts.Count > 1 ? _starts.Select((s, i) => new TocEntry($"Page {s}", i, null)).ToList() : [];
    }

    static PdfDocument OpenPdf(string path, ILog? log = null)
    {
        // from memory, so that the file can be moved or deleted while it is open
        try { return PdfDocument.Open(File.ReadAllBytes(path), new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true, Logger = log ?? new MissingFonts() }); }
        catch (PdfDocumentEncryptedException e) { throw new BookException("The PDF has a password.", e); }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException)) { throw new BookException("Damaged PDF: " + e.Message, e); }
    }

    /// <summary>The library leaves out the text of a font that it cannot read, and only writes a warning.</summary>
    sealed class MissingFonts : ILog
    {
        public bool Any;
        public void Warn(string message) => Any |= message.Contains("missing font");
        public void Debug(string message) { }
        public void Debug(string message, Exception e) { }
        public void Error(string message) { }
        public void Error(string message, Exception e) { }
    }

    public static BookMeta ReadMeta(string path)
    {
        using var pdf = OpenPdf(path);
        return MetaOf(pdf);
    }

    static BookMeta MetaOf(PdfDocument pdf)
    {
        // converters write their own name or the file name as the title
        var title = pdf.Information.Title?.Trim();
        if (string.IsNullOrEmpty(title) || JunkTitle().IsMatch(title)) title = null;
        var author = pdf.Information.Author?.Trim();
        return new BookMeta(Title: title, Creator: string.IsNullOrEmpty(author) ? null : author, Description: pdf.Information.Subject);
    }

    [GeneratedRegex(@"^(microsoft word|untitled|document\d*$)|\.(docx?|indd|tex|dvi|qxd|pdf|rtf)$", RegexOptions.IgnoreCase)]
    private static partial Regex JunkTitle();
    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
    [GeneratedRegex(@"^\W*(page|seite|стр\.?|с\.?)?\W*(\d+|[ivxlc]+)\W*((of|von|из|/)\W*\d+\W*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex PageNumber();

    public override int ChapterCount => _starts.Count;
    public override byte[]? GetCover() => null;
    public override void Dispose() { lock (_pdf) _pdf.Dispose(); }

    public override (string Name, byte[] Data)? GetImage(int chapter, string src)
    {
        var parts = src.Split('-');
        lock (_pdf)
        {
            var image = _pdf.GetPage(int.Parse(parts[1])).GetImages().ElementAt(int.Parse(parts[2]));
            var raw = image.RawBytes.ToArray();
            if (raw.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8])) return (src + ".jpg", raw);
            return image.TryGetPng(out var png) ? (src + ".png", png) : null;
        }
    }

    // ------------------------------------------------------------- one page
    sealed class Line
    {
        public string Text = "";
        public double Left, Right, Bottom, Top, Size;
        public double ColumnRight;
        public bool Mono;
        /// <summary>A row of a table: parts with wide gaps between them.</summary>
        public bool Row;
        public double Baseline;
        public List<Cell> Cells = [];
        public double Middle => (Top + Bottom) / 2;
    }

    sealed class Cell(Word first)
    {
        public readonly StringBuilder Text = new(first.Text);
        public readonly double Left = first.BoundingBox.Left;
        public double Right = first.BoundingBox.Right;
    }

    sealed record PageText(int Number, List<Line> Lines, List<(string src, double bottom)> Images, bool Failed, bool MissingText = false);

    PageText Read(int number)
    {
        lock (_pdf)
        {
            try
            {
                _missing.Any = false;
                var page = _pdf.GetPage(number);
                var words = NearestNeighbourWordExtractor.Instance.GetWords(page.Letters).SelectMany(AtNarrowSpaces).Where(w => !string.IsNullOrWhiteSpace(w.Text)).ToList();
                var lines = Columns(words).SelectMany(LinesOf).ToList();
                // not the small ones: icons, lines and bullets
                var images = page.GetImages().Select((im, i) => (im, src: $"pdf-{number}-{i}"))
                    .Where(x => x.im.BoundingBox.Width > page.Width / 8 && x.im.BoundingBox.Height > 40 && !x.im.IsImageMask)
                    .Select(x => (x.src, x.im.BoundingBox.Bottom)).ToList();
                return new PageText(number, lines, images, false, _missing.Any);
            }
            catch (Exception) { return new PageText(number, [], [], true); } // one bad page must not hide the others
        }
    }

    /// <summary>
    /// Tightly set lines have spaces that the word extractor takes for the gaps between letters. A gap is a space if it is
    /// clearly wider than the usual gap in the same word, so that l e t t e r s with equal gaps stay together.
    /// </summary>
    static IEnumerable<Word> AtNarrowSpaces(Word word)
    {
        var letters = word.Letters;
        if (letters.Count < 4 || word.TextOrientation != TextOrientation.Horizontal) return [word];
        var gaps = letters.Zip(letters.Skip(1), (a, b) => b.StartBaseLine.X - a.EndBaseLine.X).ToList();
        double space = gaps.Order().ElementAt(gaps.Count / 2) + SizeOf(word) * 0.1;
        // many wide gaps or letters on top of each other: the positions say nothing
        if (gaps.Count(g => g > space) is var n && (n == 0 || n > gaps.Count / 2) || gaps.Min() < -SizeOf(word)) return [word];
        var words = new List<Word>();
        int from = 0;
        for (int i = 1; i <= letters.Count; i++)
            if (i == letters.Count || gaps[i - 1] > space)
            {
                words.Add(new Word(letters.Skip(from).Take(i - from).ToList()));
                from = i;
            }
        return words;
    }

    static double Middle(Word w) => (w.BoundingBox.Top + w.BoundingBox.Bottom) / 2;

    /// <summary>
    /// The words in reading order, one list per column. Two columns are an empty vertical strip with text on both sides
    /// over many lines; with only a few words on one side it is a table, which is read by rows.
    /// </summary>
    static List<List<Word>> Columns(List<Word> words, int depth = 0)
    {
        if (words.Count < 40 || depth > 2) return [words];
        double left = words.Min(w => w.BoundingBox.Left), right = words.Max(w => w.BoundingBox.Right), top = words.Max(Middle);
        double band = Math.Max(4, 1.5 * words.Select(w => w.BoundingBox.Height).Order().ElementAt(words.Count / 2));
        var bands = words.GroupBy(w => (int)((top - Middle(w)) / band)).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();

        List<Word>? above = null, first = null, second = null, below = null;
        int best = 0;
        for (double x = left + (right - left) * 0.2; x < left + (right - left) * 0.8; x += 3)
            for (int from = 0, to; from < bands.Count; from = to + 1)
            {
                for (to = from; to < bands.Count && !bands[to].Any(w => w.BoundingBox.Left < x + 4 && w.BoundingBox.Right > x - 4); to++) { }
                var run = bands.GetRange(from, to - from);
                int both = run.Count(b => b.Any(w => w.BoundingBox.Right < x) && b.Any(w => w.BoundingBox.Left > x));
                if (both < 5 || both <= best) continue;
                var l = run.SelectMany(b => b).Where(w => w.BoundingBox.Right < x).ToList();
                var r = run.SelectMany(b => b).Where(w => w.BoundingBox.Left > x).ToList();
                if (Math.Min(l.Count, r.Count) < both * 4) continue;
                (best, first, second) = (both, l, r);
                above = bands.Take(from).SelectMany(b => b).ToList();
                below = bands.Skip(to).SelectMany(b => b).ToList();
            }
        if (best == 0) return [words];
        return new[] { above!, first!, second!, below! }.Where(p => p.Count > 0).SelectMany(p => Columns(p, depth + 1)).ToList();
    }

    static List<Line> LinesOf(List<Word> words)
    {
        var rows = new List<List<Word>>();
        double baseline = 0;
        foreach (var w in words.OrderByDescending(Baseline))
        {
            // a small raised number belongs to its line
            if (rows.Count == 0 || baseline - Baseline(w) > Math.Max(2, SizeOf(w) * 0.45)) { rows.Add([]); baseline = Baseline(w); }
            rows[^1].Add(w);
        }
        var lines = new List<Line>();
        foreach (var row in rows)
        {
            row.Sort((a, b) => a.BoundingBox.Left.CompareTo(b.BoundingBox.Left));
            var letters = row.SelectMany(w => w.Letters).ToList();
            double size = letters.GroupBy(l => l.PointSize).MaxBy(g => g.Count())!.Key;
            var cells = new List<Cell> { new(row[0]) };
            for (int i = 1; i < row.Count; i++)
            {
                // "1.     Title" has a wide gap too
                bool wide = row[i].BoundingBox.Left - row[i - 1].BoundingBox.Right > size * 2.5 && !(cells.Count == 1 && Number().IsMatch(cells[0].Text.ToString()));
                if (wide) cells.Add(new Cell(row[i]));
                else
                {
                    cells[^1].Text.Append(' ').Append(row[i].Text);
                    cells[^1].Right = Math.Max(cells[^1].Right, row[i].BoundingBox.Right);
                }
            }
            lines.Add(new Line
            {
                Text = TextOf(cells), Size = size, Row = cells.Count > 1, Cells = cells, Baseline = Baseline(row[0]),
                Left = row[0].BoundingBox.Left, Right = row.Max(w => w.BoundingBox.Right),
                Bottom = row.Min(w => w.BoundingBox.Bottom), Top = row.Max(w => w.BoundingBox.Top),
                Mono = row.All(w => Mono().IsMatch(w.FontName ?? "")),
            });
        }
        JoinCells(lines);
        double right = lines.Count > 0 ? lines.Max(l => l.Right) : 0;
        foreach (var l in lines) l.ColumnRight = right;
        return lines;
    }

    static string TextOf(List<Cell> cells) => Spaces().Replace(string.Join(" | ", cells.Select(c => c.Text)), " ").Trim();

    /// <summary>
    /// The second line of a cell goes into the row above. It is one only if it leaves two or more cells empty, fits into the
    /// columns, and is closer to its row than the next row is. In a table with equal distances nobody can tell, so it stays a row.
    /// </summary>
    static void JoinCells(List<Line> lines)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            var row = lines[i];
            if (row.Cells.Count < 3) continue;
            int end = i + 1;
            double down = 0;
            for (; end < lines.Count && Fits(row, lines[end]); end++)
            {
                double d = lines[end - 1].Baseline - lines[end].Baseline;
                if (d > row.Size * 1.6 || down > 0 && d > down * 1.2) break;
                down = Math.Max(down, d);
            }
            if (end == i + 1) continue;
            double apart = end < lines.Count ? lines[end - 1].Baseline - lines[end].Baseline : i > 0 ? lines[i - 1].Baseline - row.Baseline : 0;
            if (apart < down * 1.2) continue;
            // a text with wide gaps looks like a row too, but only a table has a neighbour with the same columns
            bool Same(int at) => at >= 0 && at < lines.Count && lines[at].Cells.Count(c => Column(row, c) >= 0) >= 3;
            if (!Same(i - 1) && !Same(end)) continue;
            foreach (var line in lines.GetRange(i + 1, end - i - 1))
            {
                foreach (var cell in line.Cells) Add(row.Cells[Column(row, cell)].Text, cell.Text.ToString());
                row.Bottom = line.Bottom;
            }
            row.Text = TextOf(row.Cells);
            lines.RemoveRange(i + 1, end - i - 1);
        }
    }

    static int Column(Line row, Cell cell) => row.Cells.FindIndex(c => Math.Abs(c.Left - cell.Left) < row.Size * 0.5);

    static bool Fits(Line row, Line line) => line.Cells.Count <= row.Cells.Count - 2 && Math.Abs(line.Size - row.Size) < 1
        && line.Cells.All(c => Column(row, c) is >= 0 and var i && (i + 1 == row.Cells.Count || c.Right < row.Cells[i + 1].Left));

    static double Baseline(Word w) => w.Letters[0].StartBaseLine.Y;
    static double SizeOf(Word w) => w.Letters[0].PointSize;

    [GeneratedRegex("mono|courier|consol|menlo|typewriter|cmtt|inconsolata", RegexOptions.IgnoreCase)]
    private static partial Regex Mono();
    [GeneratedRegex(@"^([•▪◦‣\uF0B7–—*-]|\(?([\d.]{1,8}|[a-zA-Z])[.)]|[\d.]{1,8})$")]
    private static partial Regex Number();
    [GeneratedRegex(@"^([•▪◦‣\uF0B7–—*-]|\(?(\d{1,2}|[a-z])[.)])\s")]
    private static partial Regex ListItem();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // ---------------------------------------------------------- paragraphs
    sealed class Part(string tag, Line line, int page)
    {
        public readonly string Tag = tag;
        public readonly StringBuilder Text = new(line.Text.Replace('\uF0B7', '•'));
        public readonly Line First = line;
        public readonly int Page = page;
        public readonly bool Item = ListItem().IsMatch(line.Text);
        public Line Last = line;
    }

    protected override string ChapterHtml(int index)
    {
        int end = index + 1 < _starts.Count ? _starts[index + 1] : _pdf.NumberOfPages + 1;
        var pages = Enumerable.Range(_starts[index], end - _starts[index]).Select(Read).ToList();

        // the letter size and the line distance that most of the text has
        double body = pages.SelectMany(p => p.Lines).GroupBy(l => Math.Round(l.Size, 1))
            .OrderByDescending(g => g.Sum(l => l.Text.Length)).Select(g => g.Key).FirstOrDefault(10);
        var steps = pages.SelectMany(p => p.Lines.Zip(p.Lines.Skip(1), (a, b) => a.Middle - b.Middle)).Where(d => d > 0).Order().ToList();
        double step = steps.Count > 0 ? steps[steps.Count / 2] : body * 1.2;
        // code in a book has a typewriter font; if most of the text has one, it is not code
        bool code = pages.Sum(p => p.Lines.Count(l => l.Mono)) < pages.Sum(p => p.Lines.Count) / 2;
        // running titles: the same line at the top or bottom of many pages
        var repeated = pages.SelectMany(p => Edges(p).SelectMany(e => e).SelectMany(r => r).Select(l => Digits().Replace(l.Text, "#")).Distinct())
            .GroupBy(t => t).Where(g => g.Count() >= 3).Select(g => g.Key).ToHashSet();
        bool Running(Line l) => PageNumber().IsMatch(l.Text) || repeated.Contains(Digits().Replace(l.Text, "#"));

        var html = new StringBuilder();
        if (Libraries.NoAsianPdf && pages.Any(p => p.MissingText))
            html.Append("<p>[Some text is missing here. If it is Chinese, Japanese or Korean, close folio and run: folio --asian-pdf]</p>\n");
        Part? open = null; // the last paragraph, which may continue on the next page
        void Close()
        {
            if (open != null) html.Append($"<{open.Tag}>{WebUtility.HtmlEncode(open.Text.ToString())}</{open.Tag}>\n");
            open = null;
        }
        foreach (var page in pages)
        {
            var images = page.Images.OrderByDescending(i => i.bottom).ToList();
            // from the edge inwards, up to the first line of real text
            var skip = Edges(page).SelectMany(e => e.TakeWhile(r => r.All(Running))).SelectMany(r => r).ToHashSet();
            string? anchor = $"<a id=\"page-{page.Number}\"></a>";
            foreach (var line in page.Lines)
            {
                if (skip.Contains(line)) continue;
                while (images.Count > 0 && images[0].bottom >= line.Middle)
                {
                    Close();
                    html.Append($"<img src=\"{images[0].src}\"/>");
                    images.RemoveAt(0);
                }
                string tag = line.Mono && code ? "pre" : line.Size > body * 1.15 && line.Text.Any(char.IsLetter) ? "h2" : "p";
                if (open != null && tag == open.Tag && GoesOn(open, line, page.Number, step)) Join(open, line, step);
                else
                {
                    Close();
                    open = new Part(tag, line, page.Number);
                    html.Append(anchor); // a paragraph that goes on belongs to the page before
                    anchor = null;
                }
            }
            if (anchor != null || images.Count > 0) Close();
            html.Append(anchor);
            foreach (var (src, _) in images) html.Append($"<img src=\"{src}\"/>");
            if (page.Failed) html.Append($"<p>[Page {page.Number} is damaged]</p>");
        }
        Close();
        if (pages.All(p => p.Lines.Count == 0) && pages.Any(p => p.Images.Count > 0))
            html.Insert(0, "<p><i>These pages are pictures without text, probably a scan.</i></p>");
        return html.ToString();
    }

    /// <summary>The last two and the first two rows of the page, each from the edge inwards.</summary>
    static List<List<Line>>[] Edges(PageText page)
    {
        var rows = page.Lines.OrderBy(l => l.Middle).GroupBy(l => Math.Round(l.Middle / 3)).Select(g => g.ToList()).ToList();
        return [rows.Take(2).ToList(), rows.AsEnumerable().Reverse().Take(2).ToList()];
    }

    /// <summary>Is the line a part of the open paragraph?</summary>
    static bool GoesOn(Part open, Line line, int page, double step)
    {
        var last = open.Last;
        double down = last.Middle - line.Middle;
        bool samePlace = page == open.Page && down > 0;
        if (open.Tag == "pre") return !samePlace || down < step * 3;
        if (line.Row || last.Row || Math.Abs(line.Size - last.Size) > 1) return false;
        if (open.Tag == "h2") return samePlace && down < line.Size * 1.8;
        bool ended = ".!?:…”»\"".Contains(last.Text[^1]);
        if (ListItem().IsMatch(line.Text) && (ended || open.Item || samePlace)) return false;
        if (!samePlace) return !ended && char.IsLower(line.Text[0]); // the next column or page
        if (down > step * 1.35) return false;
        double em = line.Size;
        if (line.Left > last.Left + em * 0.8 && !(open.Item && last == open.First)) return false;      // the first line is indented
        if (open.Item && line.Left < open.First.Left + 1) return false;                                // the text after a list
        return !(ended && last.Right < line.ColumnRight - (line.ColumnRight - last.Left) * 0.15);      // the line before ends early
    }

    static void Join(Part open, Line line, double step)
    {
        var text = open.Text;
        if (open.Tag == "pre")
        {
            double cell = Math.Max(1, (line.Right - line.Left) / line.Text.Length);
            text.Append(open.Last.Middle - line.Middle > step * 1.5 ? "\n\n" : "\n")
                .Append(' ', Math.Clamp((int)Math.Round((line.Left - open.First.Left) / cell), 0, 40)).Append(line.Text);
        }
        else
        {
            Add(text, line.Text);
        }
        open.Last = line;
    }

    static void Add(StringBuilder text, string line)
    {
        // a word that was split at the end of the line becomes one again
        bool split = text.Length > 1 && text[^1] is '-' or '\u00AD' && char.IsLetter(text[^2]) && char.IsLower(line[0]);
        if (split) text.Length--;
        else text.Append(' ');
        text.Append(line);
    }
}
