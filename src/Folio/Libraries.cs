using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using Folio.Data;

namespace Folio;

/// <summary>
/// The package has the libraries in compressed files (made by build/pack.cs), which are opened when folio
/// first needs them. In a normal build the libraries are ordinary files, and this class does nothing.
/// </summary>
public static class Libraries
{
    const string Asian = "pdf-asian";
    static readonly Dictionary<string, Assembly> Loaded = new();

    /// <summary>The PDF library in use has no character maps for Chinese, Japanese and Korean.</summary>
    public static bool NoAsianPdf { get; private set; }

    public static void Init() => AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        bool pdf = name.Name!.StartsWith("UglyToad.PdfPig");
        var file = name.Name switch
        {
            "SixLabors.ImageSharp" => "images",
            "Markdig" => "markdown",
            "Microsoft.Data.Sqlite" or "SQLitePCLRaw.core" or "SQLitePCLRaw.provider.sqlite3" => "database",
            _ => pdf ? "pdf" : null,
        };
        if (file == null) return null;
        lock (Loaded)
        {
            if (Loaded.TryGetValue(name.Name, out var known)) return known;
            var asian = AsianFile(name.Version!);
            NoAsianPdf |= pdf && !File.Exists(asian);
            var pack = pdf && !NoAsianPdf ? asian : InPackage(file);
            if (!File.Exists(pack)) return null;
            foreach (var (library, data) in Unpack(File.ReadAllBytes(pack))) Loaded[library] = context.LoadFromStream(new MemoryStream(data));
            return Loaded.GetValueOrDefault(name.Name);
        }
    };

    static string InPackage(string pack) => Path.Combine(AppContext.BaseDirectory, pack + ".br");

    /// <summary>The version is that of the PDF library, so the file stays valid until an upgrade of folio changes it.</summary>
    static string AsianFile(Version pdf) => Path.Combine(AppPaths.Root, $"{Asian}-{pdf}.br");

    static List<(string Name, byte[] Data)> Unpack(byte[] pack)
    {
        using var data = new MemoryStream();
        using (var brotli = new BrotliStream(new MemoryStream(pack), CompressionMode.Decompress)) brotli.CopyTo(data);
        data.Position = 0;
        using var reader = new BinaryReader(data);
        var libraries = new List<(string, byte[])>();
        while (data.Position < data.Length) libraries.Add((reader.ReadString(), reader.ReadBytes(reader.ReadInt32())));
        return libraries;
    }

    /// <summary><c>folio --asian-pdf</c>: downloads the complete PDF library from the release of this version.</summary>
    public static int AddAsianPdf(Version folio)
    {
        var library = typeof(Libraries).Assembly.GetReferencedAssemblies().First(a => a.Name == "UglyToad.PdfPig");
        var file = AsianFile(library.Version!);
        if (File.Exists(file) || !File.Exists(InPackage("pdf")))
        {
            Console.WriteLine("folio can already read PDFs in Chinese, Japanese and Korean");
            return 0;
        }
        Console.WriteLine("Downloading the character maps for PDFs in Chinese, Japanese and Korean...");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var pack = http.GetByteArrayAsync($"{Upgrade.Downloads}v{folio}/{Asian}.br").GetAwaiter().GetResult();
            // a damaged download, or one for another library, must not replace the one that works
            if (!Unpack(pack).Any(l => l.Name == library.Name)) throw new InvalidDataException("the file is damaged");
            File.WriteAllBytes(file + ".part", pack);
            File.Move(file + ".part", file, overwrite: true);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("ERROR: could not add the character maps: " + e.Message);
            return 1;
        }
        Console.WriteLine("Done. Open the PDF again.");
        return 0;
    }
}
