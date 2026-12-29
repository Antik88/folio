using System.Diagnostics;

namespace Folio;

/// <summary><c>folio --upgrade</c>: runs the install script if GitHub has a newer release.</summary>
public static class Upgrade
{
    const string Latest = "https://github.com/Antik88/folio/releases/latest";
    public const string Downloads = "https://github.com/Antik88/folio/releases/download/";
    const string Scripts = "https://raw.githubusercontent.com/Antik88/folio/main/";

    public static int Run(Version current)
    {
        Version? latest;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var response = http.Send(new HttpRequestMessage(HttpMethod.Head, Latest));
            response.EnsureSuccessStatusCode();
            latest = VersionOf(response.RequestMessage!.RequestUri!);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine("ERROR: could not look for a new version: " + e.Message);
            return 1;
        }
        if (latest == null)
        {
            Console.Error.WriteLine("ERROR: folio has no release yet");
            return 1;
        }
        if (latest <= current)
        {
            Console.WriteLine($"folio {current} is the latest version");
            return 0;
        }

        Console.WriteLine($"Upgrading folio {current} to {latest}");
        if (OperatingSystem.IsWindows())
        {
            // Windows locks the files of a running program, so the script starts after folio ends
            Console.WriteLine("This continues after folio exits. Wait for the message from dotnet.");
            Start("powershell", "-NoProfile", "-Command",
                $"Wait-Process -Id {Environment.ProcessId} -ErrorAction Ignore; irm {Scripts}install.ps1 | iex");
            return 0;
        }
        using var script = Start("/bin/sh", "-c", $"s=$(curl -fsSL {Scripts}install.sh) && printf '%s\\n' \"$s\" | sh");
        script.WaitForExit();
        return script.ExitCode;
    }

    /// <summary>releases/latest redirects to releases/tag/vX.Y.Z, or to releases if there is none.</summary>
    public static Version? VersionOf(Uri release) =>
        Version.TryParse(release.Segments[^1].TrimStart('v'), out var v) ? v : null;

    static Process Start(string program, params string[] args) =>
        Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false })!;
}
