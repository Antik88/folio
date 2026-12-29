using System.Text;
using System.Text.RegularExpressions;

namespace Folio.Formats.Mobi;

/// <summary>
/// Decoder for MOBI (Mobipocket 6/7), AZW and AZW3 (KF8) books, including MOBI7/KF8 combo files
/// (the KF8 part is preferred). Produces per-chapter HTML, a flattened TOC, metadata and images.
/// Images are exposed under the scheme <c>imageNNNNN.ext</c> where NNNNN is the 1-based resource
/// index relative to the first image record. All anchor ids inserted by the decoder
/// (<c>fileposNNN</c>) are unique across the whole book, and internal links are rewritten to
/// <c>href="#id"</c> even when the target lives in another chapter.
/// </summary>
public sealed class MobiDocument
{
    private readonly PalmDatabase _db;
    private readonly int _firstImage;

    public BookMeta Meta { get; }
    public IReadOnlyList<string> Chapters { get; }
    public IReadOnlyList<TocEntry> Toc { get; }
    public byte[]? Cover { get; }

    private MobiDocument(PalmDatabase db, int firstImage, BookMeta meta, List<string> chapters, List<TocEntry> toc, byte[]? cover)
    {
        _db = db;
        _firstImage = firstImage;
        Meta = meta;
        Chapters = chapters;
        Toc = toc;
        Cover = cover;
    }

    public static MobiDocument Load(string path)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            throw new IOException(e.Message, e);
        }

        try
        {
            return Parse(data);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new InvalidDataException("Corrupt or unsupported MOBI file", e);
        }
    }

    /// <summary>Returns the bytes of an image referenced as <c>src</c> in <see cref="Chapters"/>, or null.</summary>
    public byte[]? GetImage(string src)
    {
        if (string.IsNullOrEmpty(src)) return null;
        var m = ImageSrcRx.Match(src);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out int n)) return null;
        return ImageRecord(_db, _firstImage, n);
    }

    // ---------------------------------------------------------------- parsing

    private static MobiDocument Parse(byte[] data)
    {
        if (data.Length >= 4 && data[0] == 'T' && data[1] == 'P' && data[2] == 'Z')
            throw new InvalidDataException("Topaz books are not supported");

        var db = new PalmDatabase(data);
        if (db.TypeCreator != "BOOKMOBI" && db.TypeCreator != "TEXtREAd")
            throw new InvalidDataException("Not a MOBI/Kindle book");

        var h0 = new MobiHeader(db, 0);
        if (h0.Encryption != 0) throw new InvalidDataException("DRM-protected book");

        var header = h0;
        if (!h0.IsKf8 && h0.HasMobi)
        {
            int k8 = FindKf8Header(db, h0);
            if (k8 > 0)
            {
                try
                {
                    var h8 = new MobiHeader(db, k8);
                    if (h8.HasMobi && h8.TextRecordCount > 0)
                    {
                        if (h8.Encryption != 0) throw new InvalidDataException("DRM-protected book");
                        header = h8;
                    }
                }
                catch (InvalidDataException e) when (e.Message != "DRM-protected book")
                {
                    // broken KF8 part: fall back to the MOBI7 part
                }
            }
        }

        if (header.TextRecordCount == 0) throw new InvalidDataException("Book contains no text");
        if (db.Has(header.Start + 1))
        {
            var first = db.Record(header.Start + 1);
            if (first.Length >= 4 && first[0] == '%' && first[1] == 'M' && first[2] == 'O' && first[3] == 'P')
                throw new InvalidDataException("Print Replica books are not supported");
        }

        // Images. In combo files the resources are shared and live in the MOBI7 part; the KF8
        // header's own first-resource field does not point at them.
        int firstImage = header.Start > 0 ? h0.FirstImage : header.FirstImage;
        if (firstImage < 0) firstImage = h0.FirstNonBook;

        byte[] raw = ReadText(db, header);

        List<string> chapters;
        List<TocEntry> toc;
        if (header.IsKf8)
            (chapters, toc) = Kf8Builder.Build(db, header, raw, firstImage);
        else
            (chapters, toc) = Mobi7Builder.Build(db, header, raw, firstImage);

        if (chapters.Count == 0) throw new InvalidDataException("Book contains no text");

        var meta = BuildMeta(db, header);
        byte[]? cover = FindCover(db, header, h0, firstImage);
        return new MobiDocument(db, firstImage, meta, chapters, toc, cover);
    }

    private static int FindKf8Header(PalmDatabase db, MobiHeader h0)
    {
        long? b = h0.ExthInt(121);
        if (b is long k8 && k8 > 0 && k8 < db.Count && IsBoundary(db, (int)k8 - 1))
            return (int)k8;
        // Fallback: scan for the 8-byte BOUNDARY record.
        int from = Math.Max(1, h0.TextRecordCount);
        for (int i = from; i < db.Count - 1; i++)
            if (IsBoundary(db, i)) return i + 1;
        return -1;
    }

    private static bool IsBoundary(PalmDatabase db, int i)
    {
        if (!db.Has(i) || db.RecordLength(i) != 8) return false;
        return db.Record(i).SequenceEqual("BOUNDARY"u8);
    }

    private static byte[] ReadText(PalmDatabase db, MobiHeader h)
    {
        ITextDecompressor dec = h.Compression switch
        {
            1 => new NoCompression(),
            2 => new PalmDocDecompressor(),
            17480 => new HuffCdicDecompressor(db, h),
            _ => throw new InvalidDataException($"Unsupported compression type {h.Compression}"),
        };

        bool multibyte = (h.ExtraFlags & 1) != 0;
        int trailers = 0;
        for (int f = h.ExtraFlags; f > 1; f >>= 1)
            if ((f & 2) != 0) trailers++;

        var output = new ByteBuffer((int)Math.Min(h.TextLength + 4096, 64L * 1024 * 1024));
        for (int i = 1; i <= h.TextRecordCount; i++)
        {
            int rec = h.Start + i;
            if (!db.Has(rec)) break;
            var d = db.Record(rec);
            for (int t = 0; t < trailers; t++)
            {
                int num = TrailingEntrySize(d);
                if (num > d.Length) { d = default; break; }
                d = d[..^num];
            }
            if (multibyte && d.Length > 0)
            {
                int num = (d[^1] & 3) + 1;
                d = num <= d.Length ? d[..^num] : default;
            }
            dec.Decompress(d, output);
        }
        return output.ToArray();
    }

    private static int TrailingEntrySize(ReadOnlySpan<byte> d)
    {
        int num = 0;
        int start = Math.Max(0, d.Length - 4);
        for (int i = start; i < d.Length; i++)
        {
            byte v = d[i];
            if ((v & 0x80) != 0) num = 0;
            num = (num << 7) | (v & 0x7F);
        }
        return num;
    }

    // ---------------------------------------------------------------- metadata

    private static BookMeta BuildMeta(PalmDatabase db, MobiHeader h)
    {
        string? title = h.ExthString(503) ?? h.FullName;
        if (string.IsNullOrWhiteSpace(title)) title = db.Name.Replace('_', ' ').Trim();

        var creators = h.ExthStrings(100).Distinct().ToList();
        string? creator = creators.Count > 0 ? string.Join(", ", creators) : null;

        string? language = h.ExthString(524) ?? LocaleToLanguage(h.Locale);
        string? identifier = h.ExthString(104) ?? h.ExthString(112) ?? h.ExthString(113);

        return new BookMeta(
            Title: title,
            Creator: creator,
            Description: h.ExthString(103),
            Publisher: h.ExthString(101),
            Date: h.ExthString(106),
            Language: language,
            Format: h.IsKf8 ? "KF8" : "MOBI",
            Identifier: identifier,
            Tags: h.ExthStrings(105).ToList());
    }

    private static string? LocaleToLanguage(int locale)
    {
        if (locale == 0) return null;
        return (locale & 0xFF) switch
        {
            0x01 => "ar", 0x02 => "bg", 0x03 => "ca", 0x04 => "zh", 0x05 => "cs", 0x06 => "da",
            0x07 => "de", 0x08 => "el", 0x09 => "en", 0x0A => "es", 0x0B => "fi", 0x0C => "fr",
            0x0D => "he", 0x0E => "hu", 0x0F => "is", 0x10 => "it", 0x11 => "ja", 0x12 => "ko",
            0x13 => "nl", 0x14 => "no", 0x15 => "pl", 0x16 => "pt", 0x18 => "ro", 0x19 => "ru",
            0x1A => "hr", 0x1B => "sk", 0x1D => "sv", 0x1F => "tr", 0x22 => "uk", 0x2A => "vi",
            _ => null,
        };
    }

    // ---------------------------------------------------------------- images

    private static byte[]? FindCover(PalmDatabase db, MobiHeader h, MobiHeader h0, int firstImage)
    {
        foreach (int id in new[] { 201, 202 })
        {
            long? off = h.ExthInt(id) ?? h0.ExthInt(id);
            if (off is long o && o >= 0 && o < 0xFFFFFFFF)
            {
                var img = ImageRecord(db, firstImage, (int)o + 1);
                if (img != null) return img;
            }
        }
        return null;
    }

    /// <summary>Image bytes for the 1-based resource index <paramref name="n"/>, or null if that record is not an image.</summary>
    internal static byte[]? ImageRecord(PalmDatabase db, int firstImage, int n)
    {
        if (firstImage < 0 || n < 1) return null;
        int rec = firstImage + n - 1;
        if (!db.Has(rec)) return null;
        var d = db.Record(rec);
        return ImageExtension(d) != null ? d.ToArray() : null;
    }

    internal static string? ImageExtension(ReadOnlySpan<byte> d)
    {
        if (d.Length < 4) return null;
        if (d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "jpg";
        if (d[0] == 0x89 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G') return "png";
        if (d[0] == 'G' && d[1] == 'I' && d[2] == 'F' && d[3] == '8') return "gif";
        if (d[0] == 'B' && d[1] == 'M' && d.Length > 14) return "bmp";
        return null;
    }

    internal static string ImageName(PalmDatabase db, int firstImage, int n)
    {
        string ext = "jpg";
        int rec = firstImage + n - 1;
        if (firstImage >= 0 && n >= 1 && db.Has(rec))
            ext = ImageExtension(db.Record(rec)) ?? "jpg";
        return $"image{n:D5}.{ext}";
    }

    static readonly Regex ImageSrcRx = new(@"(?:^|[/\\])image(\d{1,7})\.[A-Za-z]{2,4}$");
}

/// <summary>An NCX index entry (MOBI7 uses <see cref="Pos"/>, KF8 uses <see cref="Fid"/>/<see cref="Off"/>).</summary>
internal sealed class NcxEntry
{
    public long Pos = -1;
    public long Fid = -1;
    public long Off;
    public string Label = "";
    public int Level;
    public long Parent = -1, Child1 = -1, ChildN = -1;

    public static List<NcxEntry> Read(PalmDatabase db, MobiHeader h)
    {
        var result = new List<NcxEntry>();
        if (h.Ncx < 0) return result;
        var (entries, cncx) = MobiIndex.Read(db, h.Ncx);
        var all = new List<NcxEntry>(entries.Count);
        foreach (var e in entries)
        {
            var n = new NcxEntry
            {
                Pos = e.Tag(1),
                Level = (int)Math.Max(0, e.Tag(4, 0, 0)),
                Parent = e.Tag(21),
                Child1 = e.Tag(22),
                ChildN = e.Tag(23),
            };
            if (e.Tags.TryGetValue(6, out var pf) && pf.Count >= 2)
            {
                n.Fid = pf[0];
                n.Off = pf[1];
            }
            long noffs = e.Tag(3);
            if (noffs >= 0 && cncx.TryGetValue((int)noffs, out var lbl))
                n.Label = Clean(h.Encoding.GetString(lbl));
            all.Add(n);
        }

        // Entries are stored level by level; walk the hierarchy to get reading order.
        bool hierarchical = all.Any(e => e.Child1 >= 0);
        if (!hierarchical) return all;

        var visited = new bool[all.Count];
        void Visit(int i, int depth)
        {
            if (i < 0 || i >= all.Count || visited[i] || depth > 64) return;
            visited[i] = true;
            result.Add(all[i]);
            var e = all[i];
            if (e.Child1 >= 0 && e.ChildN >= e.Child1)
                for (long c = e.Child1; c <= e.ChildN && c < all.Count; c++)
                    Visit((int)c, depth + 1);
        }
        for (int i = 0; i < all.Count; i++)
            if (all[i].Parent < 0) Visit(i, 0);
        for (int i = 0; i < all.Count; i++)
            if (!visited[i]) Visit(i, 0);
        return result;
    }

    private static string Clean(string s)
    {
        s = System.Net.WebUtility.HtmlDecode(s);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }
}

internal static class Base32
{
    public static long Decode(ReadOnlySpan<char> s)
    {
        long v = 0;
        foreach (char c in s)
        {
            int d = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'A' and <= 'V' => c - 'A' + 10,
                >= 'a' and <= 'v' => c - 'a' + 10,
                _ => -1,
            };
            if (d < 0) return -1;
            v = v * 32 + d;
            if (v > int.MaxValue) return -1;
        }
        return v;
    }
}
