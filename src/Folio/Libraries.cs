using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using Folio.Data;
using Folio.Formats;

namespace Folio;

/// <summary>
/// Libraries and the readers for some formats are add-ons: compressed files (made by build/pack.cs) that <c>folio --get</c> downloads from the
/// release of this version. In a normal build the add-ons are ordinary files next to folio.
/// </summary>
public static class Libraries
{
    /// <summary>The add-on asian-pdf contains everything of pdf, so it comes first and folio does not need both.</summary>
    static readonly (string Name, string Library, string Reads)[] AddOns =
    [
        ("images", "Folio.Images", "covers, and pictures in the text"),
        ("web", "Folio.Web", "web pages, HTML files"),
        ("asian-pdf", "Folio.Pdf", "PDF, also in Chinese, Japanese and Korean"),
        ("pdf", "Folio.Pdf", "PDF"),
        ("md", "Folio.Markdown", "Markdown"),
        ("docs", "Folio.Docs", "DOCX, DOC, TXT"),
        ("opds", "Folio.Opds", "online catalogs (folio --catalog)"),
        ("gtts", "Folio.Gtts", "read aloud with the voices of Google"),
    ];

    static readonly Dictionary<string, Assembly> Loaded = new();
    static readonly HashSet<string> Renewed = new();
    static readonly string Version = typeof(Libraries).Assembly.GetName().Version!.ToString(3);
    static string Folder => Path.Combine(AppPaths.Root, "addons");
    static string Release => $"{Upgrade.Downloads}v{Version}";

    /// <summary>The PDF library in use has no character maps for Chinese, Japanese and Korean.</summary>
    public static bool NoAsianPdf { get; private set; }

    public static void Init() => AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(name.Name!, out var known)) return known;
            var built = NextToFolio(name.Name + ".dll");
            return File.Exists(built) ? context.LoadFromAssemblyPath(built) : null;
        }
    };

    static string NextToFolio(string file) => Path.Combine(AppContext.BaseDirectory, file);

    static void Load(string pack)
    {
        foreach (var (library, data) in Unpack(File.ReadAllBytes(pack))) Loaded[library] = AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(data));
    }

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

    // --------------------------------------------------------------- add-ons
    /// <summary>An add-on uses the code of folio, so it fits only the version that it was built with.</summary>
    static string FileOf(string addOn) => Path.Combine(Folder, $"{addOn}-{Version}.br");

    static bool Has(string addOn) => File.Exists(FileOf(addOn)) || (addOn == "pdf" && Has("asian-pdf"));

    /// <summary>The files of an add-on from other versions of folio. Before 0.11 there was only one, under another name.</summary>
    static List<string> Old(string addOn)
    {
        var files = Directory.Exists(Folder) ? Directory.GetFiles(Folder, addOn + "-*.br").Where(f => f != FileOf(addOn)).ToList() : [];
        if (addOn == "asian-pdf") files.AddRange(Directory.GetFiles(AppPaths.Root, "pdf-asian-*.br"));
        return files;
    }

    /// <summary>The class Folio.AddOn in an add-on: an IAddOn, an IImages for images, an ICatalog for opds, or an ISpeech for gtts. Throws a <see cref="BookException"/> with the name of the add-on if it is not there.</summary>
    public static IAddOn AddOn(string addOn) => AddOn<IAddOn>(addOn);

    public static T AddOn<T>(string addOn)
    {
        lock (Loaded)
        {
            var library = AddOns.First(a => a.Name == addOn).Library;
            if (!Loaded.ContainsKey(library))
            {
                var built = NextToFolio(library + ".dll");
                if (File.Exists(built)) Loaded[library] = AssemblyLoadContext.Default.LoadFromAssemblyPath(built);
                else
                {
                    var found = AddOns.Where(a => a.Library == library).Select(a => a.Name).FirstOrDefault(a => File.Exists(FileOf(a)) || Renew(a))
                        ?? throw new BookException($"This needs the add-on {addOn}. Run: folio --get {addOn}") { AddOn = addOn };
                    Load(FileOf(found));
                    NoAsianPdf = found == "pdf";
                }
            }
            return (T)Activator.CreateInstance(Loaded[library].GetType("Folio.AddOn")!)!;
        }
    }

    /// <summary>Before 0.12 the package had the images, so who has covers had them.</summary>
    static bool Had(string addOn) => Old(addOn).Count > 0
        || (addOn == "images" && Directory.Exists(AppPaths.Covers) && Directory.EnumerateFiles(AppPaths.Covers, "*.thumb").Any());

    public static bool HasImages => File.Exists(NextToFolio("Folio.Images.dll")) || Has("images") || Had("images");

    /// <summary>After an upgrade of folio: the user has this add-on for the old version, so get the new one. One try, because there may be no network.</summary>
    static bool Renew(string addOn)
    {
        if (!Had(addOn) || !Renewed.Add(addOn)) return false;
        try { Download(addOn); }
        catch (BookException) { return false; }
        return true;
    }

    /// <param name="from">A web address or a folder; the release of this version if it is null.</param>
    public static void Download(string addOn, string? from = null)
    {
        from ??= Release;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var pack = Ebooks.IsUrl(from) ? http.GetByteArrayAsync($"{from}/folio-{addOn}.br").GetAwaiter().GetResult() : File.ReadAllBytes(Path.Combine(from, $"folio-{addOn}.br"));
            // a damaged download must not replace an add-on that works
            if (!Unpack(pack).Any(l => l.Name == AddOns.First(a => a.Name == addOn).Library)) throw new InvalidDataException("the file is damaged");
            Directory.CreateDirectory(Folder);
            var file = FileOf(addOn);
            File.WriteAllBytes(file + ".part", pack);
            File.Move(file + ".part", file, overwrite: true);
            foreach (var old in Old(addOn)) File.Delete(old);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            throw new BookException($"Could not get the add-on {addOn}: {e.Message}", e);
        }
    }

    /// <summary><c>folio --get NAME... [--from DIR]</c>: downloads add-ons; "all" is all of them, and without a name it lists them.
    /// "installed" is what the user had for another version: the install scripts call it after an upgrade.</summary>
    public static int Get(string[] args)
    {
        string? from = null;
        if (args.Length >= 2 && args[^2] == "--from") (from, args) = (args[^1], args[..^2]);
        if (args.Length == 0)
        {
            foreach (var a in AddOns) Console.WriteLine($"{a.Name,-11}{(Has(a.Name) ? "installed" : ""),-11}{a.Reads}");
            Console.WriteLine("\nInstall: folio --get NAME... or folio --get all");
            return 0;
        }
        if (args.FirstOrDefault(n => n is not ("all" or "installed") && AddOns.All(a => a.Name != n)) is { } unknown)
        {
            Console.Error.WriteLine($"ERROR: no add-on {unknown}. The add-ons are: {string.Join(", ", AddOns.Select(a => a.Name))}, all");
            return 1;
        }
        int result = 0;
        var names = args.Contains("all") ? AddOns.Select(a => a.Name).Where(n => n != "pdf")
            : args.Contains("installed") ? AddOns.Select(a => a.Name).Where(n => Had(n) && !Has(n)).Union(args.Where(n => n != "installed"))
            : args.Distinct();
        foreach (var name in names)
        {
            if (from == null && Has(name))
            {
                Console.WriteLine($"{name}: already installed");
                continue;
            }
            try
            {
                Download(name, from);
                Console.WriteLine($"{name}: installed ({new FileInfo(FileOf(name)).Length / 1000} KB)");
            }
            catch (BookException e)
            {
                Console.Error.WriteLine("ERROR: " + e.Message);
                result = 1;
            }
        }
        return result;
    }
}
