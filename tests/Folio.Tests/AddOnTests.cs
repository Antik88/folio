using System.Diagnostics;
using System.IO.Compression;

namespace Folio.Tests;

public sealed class AddOnTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("folio-addons-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>folio as its own process, because its folder is fixed at the start.</summary>
    (int Code, string Output) Folio(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "folio.dll"), .. args]) { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["FOLIO_HOME"] = _dir;
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd() + error.Result;
        p.WaitForExit();
        return (p.ExitCode, output);
    }

    void Pack(string addOn, string library)
    {
        using var writer = new BinaryWriter(new BrotliStream(File.Create(Path.Combine(_dir, $"folio-{addOn}.br")), CompressionLevel.Fastest));
        writer.Write(library);
        writer.Write(3);
        writer.Write(new byte[3]);
    }

    [Fact]
    public void Get_all_installs_every_add_on_and_replaces_the_old_ones()
    {
        Pack("images", "Folio.Images");
        Pack("web", "Folio.Web");
        Pack("asian-pdf", "Folio.Pdf"); // it contains pdf, so all does not need pdf
        Pack("md", "Folio.Markdown");
        Pack("docs", "Another.Library");
        var addOns = Directory.CreateDirectory(Path.Combine(_dir, "addons")).FullName;
        File.WriteAllText(Path.Combine(addOns, "web-0.0.1.br"), "old");
        File.WriteAllText(Path.Combine(addOns, "docs-0.0.1.br"), "old");
        File.WriteAllText(Path.Combine(_dir, "pdf-asian-0.1.16.0.br"), "from folio 0.10");
        string[] Names() => Directory.GetFiles(addOns).Select(f => Path.GetFileName(f)).Order().Select(n => n.Contains("-0.0.1.") ? n : n[..n.LastIndexOf('-')]).ToArray();

        var (code, output) = Folio("--get", "all", "--from", _dir);
        Assert.Equal(1, code);
        Assert.Contains("docs: the file is damaged", output);
        Assert.Equal(["asian-pdf", "docs-0.0.1.br", "images", "md", "web"], Names());
        Assert.False(File.Exists(Path.Combine(_dir, "pdf-asian-0.1.16.0.br")));

        Pack("docs", "Folio.Docs");
        Pack("opds", "Folio.Opds");
        Pack("gtts", "Folio.Gtts");
        Assert.Equal(0, Folio("--get", "all", "--from", _dir).Code);
        Assert.Equal(["asian-pdf", "docs", "gtts", "images", "md", "opds", "web"], Names());
        Assert.Contains("pdf: already installed", Folio("--get", "pdf").Output);
        Assert.Equal(1, Folio("--get", "nothing").Code);
    }

    [Fact]
    public void Get_installed_upgrades_only_the_add_ons_of_the_user()
    {
        foreach (var (addOn, library) in new[] { ("web", "Folio.Web"), ("asian-pdf", "Folio.Pdf"), ("pdf", "Folio.Pdf"), ("md", "Folio.Markdown") }) Pack(addOn, library);
        Assert.Equal((0, ""), Folio("--get", "installed", "--from", _dir));

        var addOns = Directory.CreateDirectory(Path.Combine(_dir, "addons")).FullName;
        File.WriteAllText(Path.Combine(addOns, "web-0.0.1.br"), "old");
        File.WriteAllText(Path.Combine(addOns, "pdf-0.0.1.br"), "old");
        Assert.Equal(0, Folio("--get", "installed", "--from", _dir).Code);
        var names = Directory.GetFiles(addOns).Select(f => Path.GetFileName(f)).Order().ToArray();
        Assert.Equal(["pdf", "web"], names.Select(n => n[..n.LastIndexOf('-')]));
        Assert.DoesNotContain(names, n => n.Contains("-0.0.1."));
        Assert.Equal((0, ""), Folio("--get", "installed")); // nothing to do, so no download
    }
}
