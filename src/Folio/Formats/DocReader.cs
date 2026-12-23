using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Folio.Formats;

/// <summary>
/// Word 97-2003 (.doc) → HTML: the text, the headings and the rows of tables. The names are those of Microsoft's
/// [MS-CFB] and [MS-DOC]. ponytail: no bold, images or notes; for these the user can save the file as DOCX.
/// </summary>
static class DocReader
{
    public static ReadOnlySpan<byte> Signature => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    static int I32(byte[] d, int at) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(at));
    static int U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));

    public static string ToHtml(byte[] file)
    {
        var streams = Streams(file);
        if (!streams.TryGetValue("WordDocument", out var doc)) throw new InvalidDataException("no Word document inside the file");
        if (U16(doc, 0) != 0xA5EC || U16(doc, 2) < 0xC1) throw new BookException("Word 95 and older files are not supported. Save the file as DOCX to read it.");
        int flags = U16(doc, 0x0A);
        if ((flags & 0x100) != 0) throw new BookException("The document has a password.");
        var table = streams[(flags & 0x200) != 0 ? "1Table" : "0Table"];

        int ccpText = I32(doc, 0x4C);
        var headings = Headings(doc, table);
        var html = new StringBuilder();
        var para = new StringBuilder();
        var fields = new Stack<bool>(); // true: inside the instruction of a field, which is not text
        char last = '\0';
        foreach (var (start, end, fc, wide) in Pieces(doc, table))
        {
            int count = Math.Min(end, ccpText) - start;
            if (count <= 0) continue;
            var text = (wide ? Encoding.Unicode : Encoding.GetEncoding(1252)).GetString(doc, fc, wide ? count * 2 : count);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\x13') fields.Push(true);
                else if (c == '\x14') { if (fields.TryPop(out _)) fields.Push(false); }
                else if (c == '\x15') fields.TryPop(out _);
                else if (fields.Contains(true)) { }
                else if (c == '\r' || c == '\f' || (c == '\a' && last == '\a')) // the second \a in a row ends a table row
                {
                    int at = fc + (wide ? 2 * i : i);
                    int h = c == '\r' ? headings.FirstOrDefault(x => x.from <= at && at < x.to).level : 0;
                    string tag = h > 0 ? $"h{Math.Min(h, 6)}" : "p";
                    if (!string.IsNullOrWhiteSpace(para.ToString()))
                        html.Append($"<{tag}>{para.ToString().TrimEnd(' ', '|')}</{tag}>\n");
                    para.Clear();
                }
                else if (c == '\a') para.Append(" | ");
                else if (c == '\v') para.Append("<br/>");
                else if (c == '\x1E') para.Append('\u2011');
                else if (c == '\x1F') para.Append('\u00AD');
                else if (c == '\t') para.Append(' ');
                else if (c >= ' ') para.Append(char.IsSurrogate(c) || c > 127 ? c.ToString() : WebUtility.HtmlEncode(c.ToString()));
                last = c;
            }
        }
        if (para.Length > 0) html.Append($"<p>{para}</p>");
        return html.ToString();
    }

    /// <summary>The piece table: which characters are where in the file (after a quick save they are not in order).</summary>
    static IEnumerable<(int start, int end, int fc, bool wide)> Pieces(byte[] doc, byte[] table)
    {
        int at = I32(doc, 0x1A2);
        while (table[at] == 1) at += 3 + U16(table, at + 1);
        if (table[at] != 2) throw new InvalidDataException("no piece table");
        int n = (I32(table, at + 1) - 4) / 12, cps = at + 5, pcds = cps + 4 * (n + 1);
        for (int i = 0; i < n; i++)
        {
            int fc = I32(table, pcds + 8 * i + 2);
            bool wide = (fc & 0x40000000) == 0;
            fc &= 0x3FFFFFFF;
            yield return (I32(table, cps + 4 * i), I32(table, cps + 4 * i + 4), wide ? fc : fc / 2, wide);
        }
    }

    /// <summary>File ranges of the paragraphs with a built-in heading style: these always have the numbers 1 to 9.</summary>
    static List<(int from, int to, int level)> Headings(byte[] doc, byte[] table)
    {
        var found = new List<(int, int, int)>();
        int plc = I32(doc, 0x102), n = (I32(doc, 0x106) - 4) / 8;
        for (int i = 0; i < n; i++)
        {
            int page = (I32(table, plc + 4 * (n + 1) + 4 * i) & 0x3FFFFF) * 512;
            if (page + 512 > doc.Length) continue;
            int count = doc[page + 511];
            for (int k = 0; k < count; k++)
            {
                int offset = doc[page + 4 * (count + 1) + 13 * k] * 2;
                if (offset == 0) continue;
                int istd = U16(doc, page + offset + (doc[page + offset] == 0 ? 2 : 1));
                if (istd is >= 1 and <= 9) found.Add((I32(doc, page + 4 * k), I32(doc, page + 4 * k + 4), istd));
            }
        }
        return found;
    }

    /// <summary>The streams of a compound file, a small file system inside the file.</summary>
    static Dictionary<string, byte[]> Streams(byte[] file)
    {
        int size = 1 << U16(file, 30), miniSize = 1 << U16(file, 32), cutoff = I32(file, 56);
        int perSector = size / 4;
        byte[] Sector(int n) => file.AsSpan(Math.Min(file.Length, checked((n + 1) * size)), Math.Clamp(file.Length - (n + 1) * size, 0, size)).ToArray();

        // the sector numbers of the table are in the header, and in more sectors for a large file
        var fatSectors = Enumerable.Range(0, 109).Select(i => I32(file, 76 + 4 * i)).ToList();
        for (int next = I32(file, 68), guard = 0; next >= 0 && guard < file.Length / size; guard++)
        {
            var s = Sector(next);
            for (int i = 0; i < perSector - 1; i++) fatSectors.Add(I32(s, 4 * i));
            next = I32(s, size - 4);
        }
        static int[] Ints(byte[] d) => Enumerable.Range(0, d.Length / 4).Select(i => I32(d, 4 * i)).ToArray();
        var fat = fatSectors.Where(s => s >= 0).SelectMany(s => Ints(Sector(s))).ToArray();

        static byte[] Chain(int first, int[] next, Func<int, byte[]> read)
        {
            var ms = new MemoryStream();
            for (int s = first, guard = 0; s >= 0 && s < next.Length && guard <= next.Length; s = next[s], guard++) ms.Write(read(s));
            return ms.ToArray();
        }

        var dir = Chain(I32(file, 48), fat, Sector);
        var miniFat = Ints(Chain(I32(file, 60), fat, Sector));
        byte[] mini = [];
        var streams = new Dictionary<string, byte[]>();
        for (int e = 0; e + 128 <= dir.Length; e += 128)
        {
            int first = I32(dir, e + 116), length = I32(dir, e + 120);
            if (dir[e + 66] == 5) mini = Chain(first, fat, Sector); // the root entry comes first
            if (dir[e + 66] != 2) continue;
            var name = Encoding.Unicode.GetString(dir, e, Math.Clamp(U16(dir, e + 64) - 2, 0, 62));
            var data = length >= cutoff ? Chain(first, fat, Sector)
                : Chain(first, miniFat, n => mini.AsSpan(n * miniSize, Math.Min(miniSize, mini.Length - n * miniSize)).ToArray());
            streams.TryAdd(name, data.Length > length ? data[..length] : data);
        }
        return streams;
    }
}
