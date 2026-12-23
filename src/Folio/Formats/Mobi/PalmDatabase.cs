using System.Buffers.Binary;
using System.Text;

namespace Folio.Formats.Mobi;

/// <summary>A Palm database (PDB) file held in memory: header plus record table.</summary>
internal sealed class PalmDatabase
{
    private readonly byte[] _data;
    private readonly int[] _offsets; // record start offsets, plus one terminating entry (file length)

    public string Name { get; }
    public string TypeCreator { get; } // e.g. "BOOKMOBI", "TEXtREAd"
    public int Count => _offsets.Length - 1;
    public byte[] Data => _data;

    public PalmDatabase(byte[] data)
    {
        _data = data;
        if (data.Length < 78 + 8)
            throw new InvalidDataException("File is too small to be a MOBI book");

        int nameLen = Array.IndexOf(data, (byte)0, 0, 32);
        if (nameLen < 0) nameLen = 32;
        Name = Encoding.Latin1.GetString(data, 0, nameLen);
        TypeCreator = Encoding.ASCII.GetString(data, 60, 8);

        int n = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(76));
        if (n == 0 || 78 + n * 8 > data.Length)
            throw new InvalidDataException("Invalid record table");

        _offsets = new int[n + 1];
        for (int i = 0; i < n; i++)
        {
            uint off = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(78 + i * 8));
            // Offsets past the end (truncated file) are clamped: the affected records read as empty.
            _offsets[i] = (int)Math.Min(off, (uint)data.Length);
        }
        _offsets[n] = data.Length;
        // Offsets must be non-decreasing; clamp any broken ones so slicing never fails.
        for (int i = 1; i <= n; i++)
            if (_offsets[i] < _offsets[i - 1]) _offsets[i] = _offsets[i - 1];
    }

    public bool Has(int index) => index >= 0 && index < Count;

    public ReadOnlySpan<byte> Record(int index)
    {
        if (!Has(index)) throw new InvalidDataException($"Missing record {index}");
        return _data.AsSpan(_offsets[index], _offsets[index + 1] - _offsets[index]);
    }

    public ReadOnlyMemory<byte> RecordMemory(int index)
    {
        if (!Has(index)) throw new InvalidDataException($"Missing record {index}");
        return _data.AsMemory(_offsets[index], _offsets[index + 1] - _offsets[index]);
    }

    public int RecordLength(int index) => Has(index) ? _offsets[index + 1] - _offsets[index] : 0;
}

/// <summary>PalmDOC + MOBI header (+ EXTH) found in record 0, or in the KF8 header record of a combo file.</summary>
internal sealed class MobiHeader
{
    public const int None = -1;

    public int Start { get; }
    public int Compression { get; }
    public uint TextLength { get; }
    public int TextRecordCount { get; }
    public int Encryption { get; }
    public bool HasMobi { get; }
    public int HeaderLength { get; }
    public int Codepage { get; } = 1252;
    public int Version { get; }
    public int Locale { get; }
    public string? FullName { get; }
    public int FirstNonBook { get; } = None;
    public int FirstImage { get; } = None;
    public int HuffRecord { get; } = None;
    public int HuffCount { get; }
    public int Fdst { get; } = None;
    public int FdstCount { get; }
    public int ExtraFlags { get; }
    public int Ncx { get; } = None;
    public int Skel { get; } = None;
    public int Frag { get; } = None;
    public int Guide { get; } = None;
    public Dictionary<int, List<byte[]>> Exth { get; } = new();

    public bool IsKf8 => HasMobi && (Start != 0 || Version == 8);
    public Encoding Encoding => Codepage == 65001 ? Encoding.UTF8 : MobiEncodings.Cp1252;

    public MobiHeader(PalmDatabase db, int start)
    {
        Start = start;
        var r = db.Record(start);
        if (r.Length < 16) throw new InvalidDataException("Truncated book header");

        Compression = U16(r, 0);
        TextLength = U32(r, 4);
        TextRecordCount = U16(r, 8);
        Encryption = U16(r, 12);

        HasMobi = r.Length >= 24 && r[16] == 'M' && r[17] == 'O' && r[18] == 'B' && r[19] == 'I';
        if (!HasMobi)
        {
            if (db.TypeCreator != "TEXtREAd")
                throw new InvalidDataException("Not a MOBI/Kindle book");
            FirstNonBook = start + TextRecordCount + 1;
            return;
        }

        HeaderLength = (int)U32(r, 20);
        Codepage = (int)U32(r, 28);
        Version = (int)U32(r, 36);
        int headerEnd = HeaderLength + 16;
        int Idx(int off) => IndexField(db.Record(start), off, headerEnd, start);

        FirstNonBook = Idx(0x50);
        if (0x5C + 4 <= r.Length) Locale = (int)U32(r, 0x5C);
        FirstImage = Idx(0x6C);
        if (Compression == 17480)
        {
            HuffRecord = Idx(0x70);
            HuffCount = 0x74 + 4 <= r.Length ? (int)U32(r, 0x74) : 0;
        }

        if (0x58 + 4 <= r.Length)
        {
            uint toff = U32(r, 0x54), tlen = U32(r, 0x58);
            if (tlen > 0 && toff < r.Length && toff + tlen <= r.Length)
                FullName = Encoding.GetString(r.Slice((int)toff, (int)tlen)).Trim('\0', ' ');
        }

        if (HeaderLength >= 0xE4 && Version >= 5 && 0xF4 <= r.Length)
            ExtraFlags = U16(r, 0xF2);

        if (HeaderLength + 16 >= 0xF8)
            Ncx = Idx(0xF4);

        if (IsKf8)
        {
            Frag = Idx(0xF8);
            Skel = Idx(0xFC);
            Guide = Idx(0x104);
            if (0xC8 <= r.Length) FdstCount = (int)U32(r, 0xC4);
            Fdst = FdstCount > 1 ? Idx(0xC0) : None;
        }

        // EXTH
        if (0x84 <= r.Length && (U32(r, 0x80) & 0x40) != 0)
        {
            int p = 16 + HeaderLength;
            if (p + 12 <= r.Length && r[p] == 'E' && r[p + 1] == 'X' && r[p + 2] == 'T' && r[p + 3] == 'H')
            {
                uint count = U32(r, p + 8);
                int q = p + 12;
                for (uint i = 0; i < count && q + 8 <= r.Length; i++)
                {
                    int id = (int)U32(r, q);
                    int size = (int)U32(r, q + 4);
                    if (size < 8 || q + size > r.Length) break;
                    if (!Exth.TryGetValue(id, out var list)) Exth[id] = list = new List<byte[]>();
                    list.Add(r.Slice(q + 8, size - 8).ToArray());
                    q += size;
                }
            }
        }
    }

    public string? ExthString(int id)
    {
        if (!Exth.TryGetValue(id, out var list)) return null;
        foreach (var v in list)
        {
            var s = Encoding.GetString(v).Trim('\0', ' ', '\r', '\n', '\t');
            if (s.Length > 0) return s;
        }
        return null;
    }

    public IEnumerable<string> ExthStrings(int id)
    {
        if (!Exth.TryGetValue(id, out var list)) yield break;
        foreach (var v in list)
        {
            var s = Encoding.GetString(v).Trim('\0', ' ', '\r', '\n', '\t');
            if (s.Length > 0) yield return s;
        }
    }

    public long? ExthInt(int id)
    {
        if (!Exth.TryGetValue(id, out var list) || list.Count == 0) return null;
        var v = list[0];
        return v.Length switch
        {
            1 => v[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(v),
            4 => BinaryPrimitives.ReadUInt32BigEndian(v),
            _ => null,
        };
    }

    private static int IndexField(ReadOnlySpan<byte> r, int off, int headerEnd, int start)
    {
        if (off + 4 > r.Length || off + 4 > headerEnd) return None;
        uint v = U32(r, off);
        return v == 0xFFFFFFFF ? None : (int)(v + (uint)start);
    }

    internal static int U16(ReadOnlySpan<byte> s, int off) => BinaryPrimitives.ReadUInt16BigEndian(s.Slice(off, 2));
    internal static uint U32(ReadOnlySpan<byte> s, int off) => BinaryPrimitives.ReadUInt32BigEndian(s.Slice(off, 4));
}

internal static class MobiEncodings
{
    private static Encoding? _cp1252;

    public static Encoding Cp1252
    {
        get
        {
            if (_cp1252 != null) return _cp1252;
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                _cp1252 = Encoding.GetEncoding(1252);
            }
            catch (Exception)
            {
                _cp1252 = Encoding.Latin1;
            }
            return _cp1252;
        }
    }
}
