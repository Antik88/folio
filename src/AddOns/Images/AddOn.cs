using System.Buffers.Binary;
using Folio.Browser;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace Folio;

sealed class AddOn : IImages
{
    /// <summary>The formats that folio reads. The add-on has no code for others, or to write these: build/pack.cs removes it.</summary>
    static readonly Configuration Formats = Readers();
    static readonly DecoderOptions Options = new() { Configuration = Formats, MaxFrames = 1, SkipMetadata = true };

    static Configuration Readers()
    {
        var formats = new Configuration();
        void Add(IImageFormat format, IImageFormatDetector detector, IImageDecoder decoder)
        {
            formats.ImageFormatsManager.AddImageFormatDetector(detector);
            formats.ImageFormatsManager.SetDecoder(format, decoder);
        }
        Add(JpegFormat.Instance, new JpegImageFormatDetector(), JpegDecoder.Instance);
        Add(PngFormat.Instance, new PngImageFormatDetector(), PngDecoder.Instance);
        Add(GifFormat.Instance, new GifImageFormatDetector(), GifDecoder.Instance);
        Add(BmpFormat.Instance, new BmpImageFormatDetector(), BmpDecoder.Instance);
        Add(WebpFormat.Instance, new WebpImageFormatDetector(), WebpDecoder.Instance);
        return formats;
    }

    public (int W, int H)? SizeOf(byte[] bytes)
    {
        // the library reads a PNG to its end for the size, and refuses one that is cut off
        if (IsPng(bytes)) return bytes.Length < 24 ? null : (BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)));
        if (IsBadBmp(bytes)) return null;
        try
        {
            var info = Image.Identify(Options, bytes);
            return (info.Width, info.Height);
        }
        catch (Exception e) when (e is ImageFormatException or NotSupportedException) { return null; } // e.g. SVG
    }

    static bool IsPng(byte[] bytes) => bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);

    /// <summary>
    /// A BMP says how many colors its palette has and where its pixels start. ImageSharp 3.1 takes that much memory, up to 2 GB,
    /// also when the file is much smaller (GHSA-728h-j83x-rx28).
    /// </summary>
    static bool IsBadBmp(byte[] bytes)
    {
        var bmp = bytes.AsSpan();
        if (bmp.StartsWith("BA"u8)) bmp = bmp[Math.Min(14, bmp.Length)..]; // a list of pictures: the first one follows
        if (!bmp.StartsWith("BM"u8) || bmp.Length < 18) return false;
        uint Number(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
        // the short headers of OS/2 have no number of colors
        return Number(bmp, 10) > bytes.Length || Number(bmp, 14) >= 40 && bmp.Length >= 50 && Number(bmp, 46) > bytes.Length / 4;
    }

    public RgbImage? Decode(byte[] bytes)
    {
        if (IsBadBmp(bytes)) return null;
        try
        {
            // a file that is cut off still shows its first part
            using var image = IsPng(bytes)
                ? PngDecoder.Instance.Decode<Rgba32>(new PngDecoderOptions { GeneralOptions = Options, PngCrcChunkHandling = PngCrcChunkHandling.IgnoreAll }, new MemoryStream(bytes))
                : Image.Load<Rgba32>(Options, bytes);
            var data = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(data);
            var rgb = new byte[image.Width * image.Height * 3];
            for (int i = 0, j = 0; i < data.Length; i += 4, j += 3)
            {
                // flatten transparency onto white, like a page
                int a = data[i + 3];
                rgb[j] = (byte)((data[i] * a + 255 * (255 - a)) / 255);
                rgb[j + 1] = (byte)((data[i + 1] * a + 255 * (255 - a)) / 255);
                rgb[j + 2] = (byte)((data[i + 2] * a + 255 * (255 - a)) / 255);
            }
            return new RgbImage(image.Width, image.Height, rgb);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public byte[] Encode(byte[] rgba, int w, int h)
    {
        using var image = Image.LoadPixelData<Rgba32>(Formats, rgba, w, h);
        byte[] As(IImageEncoder encoder)
        {
            using var file = new MemoryStream();
            image.Save(file, encoder);
            return file.ToArray();
        }
        // PNG is smaller for drawings, JPEG for photos
        var png = As(new PngEncoder { ColorType = PngColorType.Rgb });
        var jpg = As(new JpegEncoder { Quality = 92 });
        return png.Length <= jpg.Length ? png : jpg;
    }
}
