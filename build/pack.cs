// Makes the libraries of folio small for the package. Folio.csproj runs it on publish and pack:
//   dotnet run --file pack.cs -- OUT ILLINK FOLIO.DLL REFERENCES (a file with one path per line) CONFIGURATION
// It removes the code that folio does not use, and puts the rest into OUT/*.br, which Libraries.cs opens. In the package:
//   images.br          ImageSharp
//   database.br        the SQLite libraries
// Not in the package, folio --get downloads them from the release:
//   folio-web.br       web pages and HTML
//   folio-md.br        Markdown, with Markdig
//   folio-docs.br      DOCX, DOC and TXT
//   folio-pdf.br       PDF, with PdfPig without the character maps for Chinese, Japanese and Korean, which are half of its size
//   folio-asian-pdf.br PDF, with all of PdfPig
#:package Mono.Cecil@0.11.6
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Mono.Cecil;

var (output, illink, folio) = (args[0], args[1], args[2]);
var addOns = Path.Combine("..", "src", "AddOns");
string Built(string addOn, string library) => Path.GetFullPath(Path.Combine(addOns, addOn, "bin", args[4], "net10.0", library + ".dll"));
string web = Built("Web", "Folio.Web"), docs = Built("Docs", "Folio.Docs"), pdfReader = Built("Pdf", "Folio.Pdf"), markdownReader = Built("Markdown", "Folio.Markdown");
List<string> readers = [web, docs, pdfReader, markdownReader];
var references = File.ReadAllLines(args[3]).Where(r => r != "")
    .Concat(Directory.GetFiles(Path.GetDirectoryName(pdfReader)!, "UglyToad.*.dll")).Append(Built("Markdown", "Markdig")).ToList();
var images = Libraries("SixLabors.ImageSharp");
var pdf = Libraries("UglyToad.PdfPig");
var markdown = Libraries("Markdig");
List<string> database = [.. Libraries("Microsoft.Data.Sqlite"), .. Libraries("SQLitePCLRaw")];
List<string> all = [.. images, .. pdf, .. markdown, .. database];
var trimmed = Path.Combine(output, "trimmed");
if (Directory.Exists(trimmed)) Directory.Delete(trimmed, true);
Directory.CreateDirectory(trimmed);

var maps = CharacterMaps(pdf.Single(p => Path.GetFileName(p) == "UglyToad.PdfPig.dll"));
if (maps.Count < 50) throw new Exception("PdfPig keeps its character maps in another place now");
var substitutions = Path.Combine(output, "substitutions.xml");
File.WriteAllText(substitutions, $"""
    <linker>
      <assembly fullname="UglyToad.PdfPig">
        {string.Join("\n    ", maps.Select(m => $"<resource name=\"{m}\" action=\"remove\" />"))}
      </assembly>
      <assembly fullname="SixLabors.ImageSharp">
        <!-- the default configuration needs every image format; folio has its own configuration (RgbImage) -->
        <type fullname="SixLabors.ImageSharp.Configuration">
          <method signature="SixLabors.ImageSharp.Configuration CreateDefaultInstance()" body="stub" />
        </type>
      </assembly>
    </linker>
    """);

// folio does not use this method, but its tests do, and they must run with the trimmed library
var keep = Path.Combine(output, "keep.xml");
File.WriteAllText(keep, """
    <linker>
      <assembly fullname="Microsoft.Data.Sqlite">
        <type fullname="Microsoft.Data.Sqlite.SqliteConnection" preserve="nothing">
          <method name="ClearAllPools" />
        </type>
      </assembly>
    </linker>
    """);

List<string> options = [illink, "-a", folio, "all", "-x", keep, "-out", trimmed, "--substitutions", substitutions, "--trim-mode", "skip", "--action", "skip", "--action", "copy", "folio", "--nowarn", "IL2026;IL2072;IL2104;IL2121"];
foreach (var r in readers) options.AddRange(["-a", r, "all", "--action", "copy", Path.GetFileNameWithoutExtension(r)]);
foreach (var r in references) options.AddRange(["-reference", r]);
foreach (var l in all) options.AddRange(["--action", "link", Path.GetFileNameWithoutExtension(l)]);
using (var linker = Process.Start("dotnet", options))
{
    linker.WaitForExit();
    if (linker.ExitCode != 0) throw new Exception("illink failed");
}
foreach (var other in Directory.GetFiles(trimmed).Where(f => !all.Any(l => Path.GetFileName(l) == Path.GetFileName(f)))) File.Delete(other);
foreach (var l in all.Select(Trimmed).Where(File.Exists)) Strip(l);

var complete = Path.Combine(output, "complete");
Directory.CreateDirectory(complete);
var fonts = pdf.Single(p => Path.GetFileName(p) == "UglyToad.PdfPig.Fonts.dll");
var completeFonts = Path.Combine(complete, Path.GetFileName(fonts));
RemoveKerning(fonts, completeFonts);
RemoveKerning(Trimmed(fonts), Trimmed(fonts));

Pack("images.br", images.Select(Trimmed));
Pack("database.br", database.Select(Trimmed));
Pack("folio-web.br", [web]);
Pack("folio-docs.br", [docs]);
Pack("folio-md.br", [markdownReader, .. markdown.Select(Trimmed)]);
Pack("folio-pdf.br", [pdfReader, .. pdf.Select(Trimmed)]);
Pack("folio-asian-pdf.br", [pdfReader, .. pdf.Select(p => p == fonts ? completeFonts : p)]);

List<string> Libraries(string prefix) =>
    references.Where(r => Path.GetFileName(r).StartsWith(prefix)).ToList() is { Count: > 0 } found ? found : throw new Exception("no " + prefix);

string Trimmed(string library) => Path.Combine(trimmed, Path.GetFileName(library));

// Removes what only a compiler or a debugger reads: some attributes and the names of parameters. The properties must stay:
// PdfPig finds its own by reflection.
static void Strip(string library)
{
    HashSet<string> unused = ["CompilerGeneratedAttribute", "NullableAttribute", "NullableContextAttribute", "NullablePublicOnlyAttribute", "IsReadOnlyAttribute",
        "IsUnmanagedAttribute", "ExtensionAttribute", "TupleElementNamesAttribute", "NativeIntegerAttribute", "ParamArrayAttribute", "ObsoleteAttribute",
        "DoesNotReturnAttribute", "NotNullWhenAttribute", "MaybeNullWhenAttribute", "MemberNotNullAttribute", "DebuggerHiddenAttribute", "DebuggerDisplayAttribute",
        "DebuggerBrowsableAttribute", "DebuggerStepThroughAttribute", "IteratorStateMachineAttribute", "AsyncStateMachineAttribute", "EditorBrowsableAttribute"];
    void Clean(ICustomAttributeProvider at)
    {
        if (!at.HasCustomAttributes) return;
        foreach (var a in at.CustomAttributes.Where(a => unused.Contains(a.AttributeType.Name)).ToList()) at.CustomAttributes.Remove(a);
    }
    using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(library)));
    foreach (var type in assembly.MainModule.GetTypes())
    {
        Clean(type);
        foreach (var g in type.GenericParameters) Clean(g);
        foreach (var f in type.Fields) Clean(f);
        foreach (var m in type.Methods)
        {
            Clean(m);
            Clean(m.MethodReturnType);
            foreach (var g in m.GenericParameters) Clean(g);
            foreach (var p in m.Parameters)
            {
                Clean(p);
                if (m.IsPInvokeImpl || !m.HasBody) continue; // calls to native code need the rest
                p.Name = "";
                p.Constant = null;
                p.HasConstant = false;
                p.Attributes = ParameterAttributes.None;
            }
        }
    }
    assembly.Write(library);
}

// The standard fonts of PDF have a table with the distance between pairs of letters. It is for programs that write or draw a PDF:
// in a file that folio reads, the letters have positions.
static void RemoveKerning(string library, string output)
{
    using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(library)));
    var resources = assembly.MainModule.Resources;
    int found = 0;
    for (int i = 0; i < resources.Count; i++)
    {
        if (resources[i] is not EmbeddedResource font || !font.Name.EndsWith(".afm")) continue;
        var text = Encoding.Latin1.GetString(font.GetResourceData());
        int from = text.IndexOf("StartKernData"), to = text.IndexOf("EndKernData");
        if (from < 0 || to < from) continue; // a typewriter font has none
        resources[i] = new EmbeddedResource(font.Name, font.Attributes, Encoding.Latin1.GetBytes(text[..from] + text[(to + "EndKernData".Length)..].TrimStart()));
        found++;
    }
    if (found == 0) throw new Exception("PdfPig keeps its kerning tables in another place now");
    assembly.Write(output);
}

static List<string> CharacterMaps(string library)
{
    using var pe = new PEReader(File.OpenRead(library));
    var meta = pe.GetMetadataReader();
    return meta.ManifestResources.Select(h => meta.GetString(meta.GetManifestResource(h).Name)).Where(n => n.Contains(".CMap.") && !n.Contains(".Identity-")).ToList();
}

void Pack(string name, IEnumerable<string> libraries)
{
    using var data = new MemoryStream();
    using (var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true))
        foreach (var file in libraries.Where(File.Exists)) // illink drops a library without used code
        {
            var bytes = File.ReadAllBytes(file);
            writer.Write(Path.GetFileNameWithoutExtension(file));
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    // the largest window finds what the libraries and maps have in common
    var packed = new byte[BrotliEncoder.GetMaxCompressedLength((int)data.Length)];
    if (!BrotliEncoder.TryCompress(data.GetBuffer().AsSpan(0, (int)data.Length), packed, out int size, 11, 24)) throw new Exception("could not pack " + name);
    File.WriteAllBytes(Path.Combine(output, name), packed[..size]);
    Console.WriteLine($"{name}: {size / 1000} KB");
}
