using System.Buffers.Binary;

namespace Folio.Formats.Mobi;

/// <summary>Growable byte buffer used as decompression output.</summary>
internal sealed class ByteBuffer
{
    private byte[] _buf;
    public int Count { get; private set; }

    public ByteBuffer(int capacity = 4096) => _buf = new byte[Math.Max(16, capacity)];

    public byte this[int i] => _buf[i];
    public ReadOnlySpan<byte> Span => _buf.AsSpan(0, Count);

    private void Ensure(int extra)
    {
        if (Count + extra <= _buf.Length) return;
        int size = Math.Max(_buf.Length * 2, Count + extra);
        Array.Resize(ref _buf, size);
    }

    public void Add(byte b)
    {
        Ensure(1);
        _buf[Count++] = b;
    }

    public void Add(ReadOnlySpan<byte> s)
    {
        Ensure(s.Length);
        s.CopyTo(_buf.AsSpan(Count));
        Count += s.Length;
    }

    /// <summary>LZ77 back-reference copy (byte by byte so overlapping runs work).</summary>
    public void CopyBack(int distance, int length)
    {
        Ensure(length);
        int src = Count - distance;
        for (int i = 0; i < length; i++)
            _buf[Count++] = _buf[src + i];
    }

    public byte[] ToArray() => _buf.AsSpan(0, Count).ToArray();
}

internal interface ITextDecompressor
{
    void Decompress(ReadOnlySpan<byte> input, ByteBuffer output);
}

internal sealed class NoCompression : ITextDecompressor
{
    public void Decompress(ReadOnlySpan<byte> input, ByteBuffer output) => output.Add(input);
}

/// <summary>PalmDOC LZ77 variant (compression type 2).</summary>
internal sealed class PalmDocDecompressor : ITextDecompressor
{
    public void Decompress(ReadOnlySpan<byte> input, ByteBuffer output)
    {
        int recordStart = output.Count;
        int p = 0;
        while (p < input.Length)
        {
            int c = input[p++];
            if (c >= 1 && c <= 8)
            {
                int n = Math.Min(c, input.Length - p);
                output.Add(input.Slice(p, n));
                p += n;
            }
            else if (c < 128)
            {
                output.Add((byte)c);
            }
            else if (c >= 192)
            {
                output.Add((byte)' ');
                output.Add((byte)(c ^ 128));
            }
            else if (p < input.Length)
            {
                c = (c << 8) | input[p++];
                int m = (c >> 3) & 0x07FF;
                int n = (c & 7) + 3;
                // A corrupt back-reference is skipped rather than failing the whole book.
                if (m > 0 && m <= output.Count - recordStart)
                    output.CopyBack(m, n);
            }
        }
    }
}

/// <summary>HUFF/CDIC decompression (compression type 17480, "DH").</summary>
internal sealed class HuffCdicDecompressor : ITextDecompressor
{
    private readonly int[] _d1Len = new int[256];
    private readonly bool[] _d1Term = new bool[256];
    private readonly ulong[] _d1Max = new ulong[256];
    private readonly ulong[] _minCode = new ulong[33];
    private readonly ulong[] _maxCode = new ulong[33];
    private readonly List<byte[]?> _dict = new();
    private readonly List<bool> _dictDone = new();
    private int _depth;

    public HuffCdicDecompressor(PalmDatabase db, MobiHeader h)
    {
        if (h.HuffRecord < 0 || h.HuffCount < 1)
            throw new InvalidDataException("Missing HUFF/CDIC records");
        LoadHuff(db.Record(h.HuffRecord));
        for (int i = 1; i < h.HuffCount; i++)
            LoadCdic(db.Record(h.HuffRecord + i));
    }

    private void LoadHuff(ReadOnlySpan<byte> huff)
    {
        if (huff.Length < 24 || huff[0] != 'H' || huff[1] != 'U' || huff[2] != 'F' || huff[3] != 'F'
            || MobiHeader.U32(huff, 4) != 0x18)
            throw new InvalidDataException("Invalid HUFF record");
        int off1 = (int)MobiHeader.U32(huff, 8), off2 = (int)MobiHeader.U32(huff, 12);
        for (int i = 0; i < 256; i++)
        {
            uint v = MobiHeader.U32(huff, off1 + i * 4);
            int codelen = (int)(v & 0x1F);
            if (codelen == 0) throw new InvalidDataException("Invalid HUFF table");
            _d1Len[i] = codelen;
            _d1Term[i] = (v & 0x80) != 0;
            _d1Max[i] = (((ulong)(v >> 8) + 1) << (32 - codelen)) - 1;
        }
        _minCode[0] = 0;
        _maxCode[0] = (1UL << 32) - 1;
        for (int codelen = 1; codelen <= 32; codelen++)
        {
            ulong min = MobiHeader.U32(huff, off2 + (codelen - 1) * 8);
            ulong max = MobiHeader.U32(huff, off2 + (codelen - 1) * 8 + 4);
            _minCode[codelen] = min << (32 - codelen);
            _maxCode[codelen] = ((max + 1) << (32 - codelen)) - 1;
        }
    }

    private void LoadCdic(ReadOnlySpan<byte> cdic)
    {
        if (cdic.Length < 16 || cdic[0] != 'C' || cdic[1] != 'D' || cdic[2] != 'I' || cdic[3] != 'C'
            || MobiHeader.U32(cdic, 4) != 0x10)
            throw new InvalidDataException("Invalid CDIC record");
        int phrases = (int)MobiHeader.U32(cdic, 8);
        int bits = (int)MobiHeader.U32(cdic, 12);
        int n = Math.Min(1 << bits, phrases - _dict.Count);
        for (int i = 0; i < n; i++)
        {
            int off = MobiHeader.U16(cdic, 16 + i * 2);
            int blen = MobiHeader.U16(cdic, 16 + off);
            int len = blen & 0x7FFF;
            int s = 18 + off;
            if (s + len > cdic.Length) len = Math.Max(0, cdic.Length - s);
            _dict.Add(cdic.Slice(s, len).ToArray());
            _dictDone.Add((blen & 0x8000) != 0);
        }
    }

    public void Decompress(ReadOnlySpan<byte> input, ByteBuffer output)
    {
        var data = new byte[input.Length + 8];
        input.CopyTo(data);
        Unpack(data, input.Length, output);
    }

    private void Unpack(byte[] data, int length, ByteBuffer output)
    {
        if (++_depth > 32) throw new InvalidDataException("Corrupt HUFF/CDIC data");
        try
        {
            long bitsLeft = (long)length * 8;
            int pos = 0;
            ulong x = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(pos));
            int n = 32;
            while (true)
            {
                if (n <= 0)
                {
                    pos += 4;
                    x = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(pos));
                    n += 32;
                }
                ulong code = (x >> n) & 0xFFFFFFFFUL;
                int idx = (int)(code >> 24);
                int codelen = _d1Len[idx];
                ulong maxcode = _d1Max[idx];
                if (!_d1Term[idx])
                {
                    while (codelen < 32 && code < _minCode[codelen]) codelen++;
                    maxcode = _maxCode[codelen];
                }
                n -= codelen;
                bitsLeft -= codelen;
                if (bitsLeft < 0) break;

                ulong r = (maxcode - code) >> (32 - codelen);
                if (r >= (ulong)_dict.Count) throw new InvalidDataException("Corrupt HUFF/CDIC data");
                int ri = (int)r;
                var slice = _dict[ri] ?? throw new InvalidDataException("Corrupt HUFF/CDIC data (recursive entry)");
                if (!_dictDone[ri])
                {
                    _dict[ri] = null;
                    var tmp = new ByteBuffer(slice.Length * 4);
                    var padded = new byte[slice.Length + 8];
                    slice.CopyTo(padded, 0);
                    Unpack(padded, slice.Length, tmp);
                    slice = tmp.ToArray();
                    _dict[ri] = slice;
                    _dictDone[ri] = true;
                }
                output.Add(slice);
            }
        }
        finally
        {
            _depth--;
        }
    }
}
