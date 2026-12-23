using System.Text;

namespace Folio.Formats.Mobi;

internal sealed record IndexEntry(byte[] Text, Dictionary<int, List<long>> Tags)
{
    public long Tag(int tag, int i = 0, long fallback = -1) =>
        Tags.TryGetValue(tag, out var v) && v.Count > i ? v[i] : fallback;

    public string TextAscii => Encoding.Latin1.GetString(Text);
}

/// <summary>Reader for MOBI INDX structures (NCX, SKEL, FRAG, guide indexes) plus their CNCX string tables.</summary>
internal static class MobiIndex
{
    public static (List<IndexEntry> Entries, Dictionary<int, byte[]> Cncx) Read(PalmDatabase db, int idx)
    {
        var entries = new List<IndexEntry>();
        var cncx = new Dictionary<int, byte[]>();
        if (idx < 0 || !db.Has(idx)) return (entries, cncx);

        var main = db.Record(idx);
        if (!IsIndx(main)) throw new InvalidDataException("Index record is not INDX");
        int headerLen = (int)MobiHeader.U32(main, 4);
        int indexCount = (int)MobiHeader.U32(main, 24);
        int nCncx = (int)MobiHeader.U32(main, 52);

        // CNCX string records follow the index data records.
        int recOff = 0;
        for (int j = 0; j < nCncx; j++)
        {
            int rec = idx + indexCount + 1 + j;
            if (!db.Has(rec)) break;
            ReadCncx(db.Record(rec), recOff, cncx);
            recOff += 0x10000;
        }

        var (controlByteCount, tagTable) = ReadTagSection(main, headerLen);

        for (int i = idx + 1; i <= idx + indexCount && db.Has(i); i++)
        {
            var data = db.Record(i);
            if (!IsIndx(data)) continue;
            int idxtPos = (int)MobiHeader.U32(data, 20);
            int entryCount = (int)MobiHeader.U32(data, 24);
            if (idxtPos + 4 + entryCount * 2 > data.Length) continue;
            var positions = new int[entryCount + 1];
            for (int j = 0; j < entryCount; j++)
                positions[j] = MobiHeader.U16(data, idxtPos + 4 + 2 * j);
            positions[entryCount] = idxtPos;

            for (int j = 0; j < entryCount; j++)
            {
                int start = positions[j], end = positions[j + 1];
                if (start >= data.Length || end > data.Length || start >= end) continue;
                int textLen = data[start];
                if (start + 1 + textLen > end) continue;
                var text = data.Slice(start + 1, textLen).ToArray();
                var tags = GetTagMap(controlByteCount, tagTable, data, start + 1 + textLen, end);
                entries.Add(new IndexEntry(text, tags));
            }
        }
        return (entries, cncx);
    }

    private static bool IsIndx(ReadOnlySpan<byte> d) =>
        d.Length >= 0xC0 && d[0] == 'I' && d[1] == 'N' && d[2] == 'D' && d[3] == 'X';

    private static void ReadCncx(ReadOnlySpan<byte> d, int recOff, Dictionary<int, byte[]> cncx)
    {
        int offset = 0;
        while (offset < d.Length)
        {
            if (d[offset] == 0) break;
            int start = offset;
            var (consumed, len) = ReadVwi(d, offset);
            offset += consumed;
            if (len < 0 || offset + len > d.Length) break;
            cncx[start + recOff] = d.Slice(offset, (int)len).ToArray();
            offset += (int)len;
        }
    }

    /// <summary>Forward variable-width integer: 7 bits per byte, high bit marks the last byte.</summary>
    private static (int Consumed, long Value) ReadVwi(ReadOnlySpan<byte> d, int offset)
    {
        long value = 0;
        int consumed = 0;
        while (offset + consumed < d.Length)
        {
            byte v = d[offset + consumed++];
            value = (value << 7) | (uint)(v & 0x7F);
            if ((v & 0x80) != 0) break;
            if (consumed > 9) break;
        }
        return (consumed, value);
    }

    private static (int ControlByteCount, List<(int Tag, int Values, int Mask, int End)> Table) ReadTagSection(ReadOnlySpan<byte> d, int start)
    {
        var tags = new List<(int, int, int, int)>();
        if (start + 12 > d.Length || d[start] != 'T' || d[start + 1] != 'A' || d[start + 2] != 'G' || d[start + 3] != 'X')
            return (0, tags);
        int firstEntryOffset = (int)MobiHeader.U32(d, start + 4);
        int controlByteCount = (int)MobiHeader.U32(d, start + 8);
        for (int i = 12; i + 4 <= firstEntryOffset && start + i + 4 <= d.Length; i += 4)
        {
            int p = start + i;
            tags.Add((d[p], d[p + 1], d[p + 2], d[p + 3]));
        }
        return (controlByteCount, tags);
    }

    private static int CountBits(int v)
    {
        int c = 0;
        for (int i = 0; i < 8; i++, v >>= 1) c += v & 1;
        return c;
    }

    private static Dictionary<int, List<long>> GetTagMap(int controlByteCount, List<(int Tag, int Values, int Mask, int End)> tagTable,
        ReadOnlySpan<byte> d, int startPos, int endPos)
    {
        var map = new Dictionary<int, List<long>>();
        var found = new List<(int Tag, int? ValueCount, long? ValueBytes, int PerEntry)>();
        int controlByteIndex = 0;
        int dataStart = startPos + controlByteCount;

        foreach (var (tag, perEntry, mask0, endFlag) in tagTable)
        {
            if (endFlag == 1)
            {
                controlByteIndex++;
                continue;
            }
            if (startPos + controlByteIndex >= d.Length) break;
            int mask = mask0;
            int value = d[startPos + controlByteIndex] & mask;
            if (value == 0) continue;
            if (value == mask)
            {
                if (CountBits(mask) > 1)
                {
                    var (consumed, v) = ReadVwi(d, dataStart);
                    dataStart += consumed;
                    found.Add((tag, null, v, perEntry));
                }
                else
                {
                    found.Add((tag, 1, null, perEntry));
                }
            }
            else
            {
                while ((mask & 1) == 0 && mask != 0)
                {
                    mask >>= 1;
                    value >>= 1;
                }
                found.Add((tag, value, null, perEntry));
            }
        }

        foreach (var (tag, valueCount, valueBytes, perEntry) in found)
        {
            var values = new List<long>();
            if (valueCount is int count)
            {
                for (int i = 0; i < count * perEntry && dataStart < endPos; i++)
                {
                    var (consumed, v) = ReadVwi(d, dataStart);
                    dataStart += consumed;
                    values.Add(v);
                }
            }
            else
            {
                long total = 0;
                while (total < valueBytes && dataStart < endPos)
                {
                    var (consumed, v) = ReadVwi(d, dataStart);
                    dataStart += consumed;
                    total += consumed;
                    values.Add(v);
                }
            }
            map[tag] = values;
        }
        return map;
    }
}
