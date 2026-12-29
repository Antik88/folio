using System.Diagnostics;
using System.Text.RegularExpressions;
using Folio.Data;
using Folio.Formats;

namespace Folio.Reading;

/// <summary>Programs outside folio: the user's commands and converters, image viewer, dictionary and text-to-speech.</summary>
public static class External
{
    static readonly string[] ViewerPresets = ["feh", "imv", "gio", "gnome-open", "gvfs-open", "xdg-open", "kde-open", "firefox"];
    static readonly string[] DictPresets = ["wkdict", "sdcv", "dict"];

    public static string? Which(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        if (Path.IsPathRooted(cmd)) return File.Exists(cmd) ? cmd : null;
        var exts = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';').Append("") // "code" next to "code.cmd" is a script for Linux
            : [""];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Length == 0) continue;
            foreach (var ext in exts)
            {
                var p = Path.Combine(dir, cmd + ext);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    /// <summary>
    /// A command line from the settings, with each {name} replaced by its value. There is no shell, and a value stays inside
    /// its argument, so text from a book cannot become a command.
    /// </summary>
    /// <exception cref="InvalidOperationException">The program is not there, or a value is not safe for it.</exception>
    public static ProcessStartInfo Command(string line, Func<string, string?> value)
    {
        var parts = Argument.Matches(line).Select(m => m.Value.Replace("\"", "")).ToList();
        if (parts.Count == 0) throw new InvalidOperationException("The command is empty");
        var exe = Which(parts[0]) ?? throw new InvalidOperationException($"Program not found: {parts[0]}");
        // cmd.exe reads its arguments again as a command line, whatever quotes they have
        bool batch = OperatingSystem.IsWindows() && (Path.GetExtension(exe).ToLowerInvariant() is ".cmd" or ".bat"
            || Path.GetFileName(exe).Equals("cmd.exe", StringComparison.OrdinalIgnoreCase));
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var part in parts.Skip(1))
            psi.ArgumentList.Add(Placeholder.Replace(part, m =>
            {
                var v = value(m.Groups[1].Value);
                if (batch && v != null && v.AsSpan().IndexOfAny("\"%&|<>^\r\n") >= 0)
                    throw new InvalidOperationException($"{Path.GetFileName(exe)} is a batch program, and {m.Value} has a character that is not safe for it");
                return v ?? m.Value;
            }));
        return psi;
    }

    static readonly Regex Argument = new("""(?:"[^"]*"|[^\s"])+""");
    static readonly Regex Placeholder = new(@"\{(\w+)\}");

    static Process StartHidden(ProcessStartInfo psi)
    {
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.CreateNoWindow = true;
        var p = Process.Start(psi)!;
        p.StandardInput.Close();
        return p;
    }

    /// <summary>Run a program to its end, or until <paramref name="stop"/>.</summary>
    public static (bool Ok, byte[] Output, string Error) Run(ProcessStartInfo psi, CancellationToken stop)
    {
        using var p = StartHidden(psi);
        using var output = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(output, CancellationToken.None);
        var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            Task.WaitAll([copy, error, p.WaitForExitAsync(stop)], stop);
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception) { }
            return (false, [], "The program was stopped");
        }
        return p.ExitCode == 0 ? (true, output.ToArray(), error.Result)
            : (false, output.ToArray(), error.Result.Trim() is { Length: > 0 } text ? Plain(text) : $"Exit code {p.ExitCode}");
    }

    /// <summary>Start a program and do not wait for it. Its output must not appear on the screen of folio.</summary>
    public static void Start(ProcessStartInfo psi)
    {
        var p = StartHidden(psi);
        p.BeginOutputReadLine(); // a full pipe would stop the program
        p.BeginErrorReadLine();
    }

    /// <summary>The output of a program as text, without the codes that control a terminal.</summary>
    public static string Decode(byte[] output) => Plain(TextBook.DecodeText(output));
    static string Plain(string text) => Control.Replace(text.Replace("\t", "    "), "");

    static readonly Regex Control = new(@"\x1b\[[0-?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(\x07|\x1b\\)|[\x00-\x09\x0b-\x1f\x7f-\x9f]");

    static string FirstWord(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    /// <summary>Command line that opens an image, or "" to use the OS default handler.</summary>
    public static string? ImageViewer(ReaderSettings s)
    {
        if (s.DefaultViewer != "auto" && Which(FirstWord(s.DefaultViewer)) != null) return s.DefaultViewer;
        if (OperatingSystem.IsWindows()) return "";
        if (OperatingSystem.IsMacOS()) return "open";
        foreach (var v in ViewerPresets)
            if (Which(v) != null) return v == "gio" ? "gio open" : v;
        return null;
    }

    /// <summary>
    /// File extension for a raster image, from its first bytes; null for anything else.
    /// Names and types inside a book are not trusted: the OS runs a file by its extension.
    /// </summary>
    public static string? ImageExtension(ReadOnlySpan<byte> d) =>
        d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
        : d.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? ".png"
        : d.StartsWith("GIF87a"u8) || d.StartsWith("GIF89a"u8) ? ".gif"
        // "BM" alone is too weak: also check the size of the header that follows
        : d.Length >= 18 && d.StartsWith("BM"u8)
          && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d[14..]) is 12 or 40 or 52 or 56 or 64 or 108 or 124 ? ".bmp"
        : d.Length >= 12 && d.StartsWith("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8) ? ".webp"
        : null;

    public static void OpenImage(string viewer, string file)
    {
        if (viewer == "")
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            return;
        }
        var parts = viewer.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var psi = new ProcessStartInfo(parts[0])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in parts.Skip(1)) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(file);
        Process.Start(psi);
    }

    public static string? DictionaryClient(ReaderSettings s)
    {
        if (s.DictionaryClient != "auto" && Which(FirstWord(s.DictionaryClient)) != null) return s.DictionaryClient;
        foreach (var d in DictPresets)
            if (Which(d) != null) return d == "sdcv" ? "sdcv -n" : d;
        return null;
    }

    /// <summary>Runs the dictionary; (ok, text).</summary>
    public static (bool Ok, string Text) Define(string client, string word)
    {
        try
        {
            var run = Run(Command(client + " {word}", _ => word), CancellationToken.None);
            return run.Ok ? (true, Decode(run.Output)) : (false, run.Error);
        }
        catch (Exception e)
        {
            return (false, e.Message);
        }
    }
}

/// <summary>Text to speech: one page at a time, stoppable.</summary>
public abstract class Speaker
{
    protected Process? Proc;
    public abstract string Name { get; }
    public abstract void Speak(string text);
    public virtual bool IsDone => Proc == null || Proc.HasExited;

    public virtual void Stop()
    {
        try { if (Proc is { HasExited: false }) Proc.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }

    /// <summary>"de-DE", "deu" → "de"; "" when unknown.</summary>
    public static string TwoLetter(string? language)
    {
        try
        {
            var two = new System.Globalization.CultureInfo((language ?? "").Trim()).TwoLetterISOLanguageName;
            return two.Length == 2 && two.All(char.IsAsciiLetter) && two != "iv" ? two : "";
        }
        catch (System.Globalization.CultureNotFoundException) { return ""; }
    }

    public virtual void Cleanup()
    {
        Proc?.Dispose();
        Proc = null;
    }

    protected Process StartWithStdin(string exe, IEnumerable<string> args, string stdin)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        p.StandardInput.Write(stdin);
        p.StandardInput.Close();
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    /// <param name="s">Preferred engine and its arguments.</param>
    /// <param name="language">The book's language tag ("be", "de-DE"), used to pick a voice.</param>
    public static Speaker? Create(ReaderSettings s, string? language = null)
    {
        var all = new List<Func<Speaker?>>
        {
            () => OperatingSystem.IsWindows() ? new SapiSpeaker(s.TTSEngineArgs, TwoLetter(language)) : null,
            () => External.Which("espeak-ng") != null ? new EspeakSpeaker("espeak-ng", s.TTSEngineArgs) : null,
            () => External.Which("espeak") != null ? new EspeakSpeaker("espeak", s.TTSEngineArgs) : null,
            () => External.Which("mimic") != null ? new ArgSpeaker("mimic", ["-t"], s.TTSEngineArgs) : null,
            () => External.Which("pico2wave") != null && External.Which("play") != null ? new PicoSpeaker(s.TTSEngineArgs) : null,
            () => External.Which("gtts-cli") is { } gtts && External.Which("mpv") is { } mpv ? new GttsSpeaker(gtts, mpv, s.TTSEngineArgs, TwoLetter(language)) : null,
        };
        if (!string.IsNullOrEmpty(s.PreferredTTSEngine))
        {
            foreach (var f in all)
                if (f() is { } sp && sp.Name == s.PreferredTTSEngine) return sp;
        }
        foreach (var f in all)
            if (f() is { } sp) return sp;
        return null;
    }
}

/// <summary>Windows' built-in voices through System.Speech (PowerShell).</summary>
sealed class SapiSpeaker(List<string> args, string language) : Speaker
{
    public override string Name => "sapi";

    public override void Speak(string text)
    {
        // optional args: a voice name and/or a rate, e.g. ["Microsoft Irina Desktop", "1"]
        string voice = args.FirstOrDefault(a => !int.TryParse(a, out _)) ?? "";
        string rate = args.FirstOrDefault(a => int.TryParse(a, out _)) ?? "0";
        string script =
            "[Console]::InputEncoding=[Text.Encoding]::UTF8;" +
            "Add-Type -AssemblyName System.Speech;" +
            "$s=New-Object System.Speech.Synthesis.SpeechSynthesizer;" +
            (voice.Length > 0 ? $"try{{$s.SelectVoice('{voice.Replace("'", "''")}')}}catch{{}};" : "") +
            $"$s.Rate={rate};" +
            "$t=[Console]::In.ReadToEnd();" +
            // a voice for the book's language; Cyrillic text without one gets a Russian voice
            (voice.Length == 0 ? $"$l='{language}';" +
                "function Pick($c){if($s.Voice.Culture.TwoLetterISOLanguageName -eq $c){return $true};" +
                "$v=$s.GetInstalledVoices()|?{$_.Enabled -and $_.VoiceInfo.Culture.TwoLetterISOLanguageName -eq $c}|select -First 1;" +
                "if($v){$s.SelectVoice($v.VoiceInfo.Name);return $true};return $false};" +
                "if(-not ($l -and (Pick $l)) -and $t -match '[\\u0400-\\u04FF]'){[void](Pick 'ru')};" : "") +
            "$s.Speak($t)";
        Proc = StartWithStdin("powershell", ["-NoProfile", "-NonInteractive", "-Command", script], text);
    }
}

sealed class EspeakSpeaker(string cmd, List<string> args) : Speaker
{
    public override string Name => cmd;
    public override void Speak(string text) => Proc = StartWithStdin(cmd, args.Append("--stdin"), text);
}

sealed class ArgSpeaker(string cmd, string[] before, List<string> args) : Speaker
{
    public override string Name => cmd;

    public override void Speak(string text)
    {
        var psi = new ProcessStartInfo(cmd) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var a in before) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(text);
        Proc = Process.Start(psi);
    }
}

/// <summary>Google's voices: gtts-cli downloads the speech, and mpv plays it while it arrives.</summary>
sealed class GttsSpeaker(string gtts, string mpv, List<string> args, string language) : Speaker
{
    Process? _gtts;
    Task _playing = Task.CompletedTask;
    public override string Name => "gtts-mpv";

    /// <summary>Throws if a program failed: without a network the page would be "done" at once, and folio would turn all pages.</summary>
    public override bool IsDone
    {
        get
        {
            if (!_playing.IsCompleted) return false;
            _playing.GetAwaiter().GetResult();
            return true;
        }
    }

    public override void Speak(string text)
    {
        _playing = Task.CompletedTask;
        if (!text.Any(char.IsLetterOrDigit)) return; // gtts-cli fails on a page with only a picture
        bool chosen = language == "" || args.Any(a => a.StartsWith("-l") || a.StartsWith("--lang"));
        var download = Start(gtts, [.. chosen ? args : ["-l", language == "be" ? "ru" : language, .. args], "-"]); // Google has no Belarusian voice
        _gtts = download;
        var player = Proc = Start(mpv, ["--no-terminal", "--no-video", "-"]);
        _playing = Task.Run(async () =>
        {
            var error = download.StandardError.ReadToEndAsync();
            _ = player.StandardOutput.ReadToEndAsync();
            _ = player.StandardError.ReadToEndAsync();
            try
            {
                await download.StandardInput.WriteAsync(text);
                download.StandardInput.Close();
            }
            catch (IOException) { } // it stopped before it read the text: its own error comes below
            await download.StandardOutput.BaseStream.CopyToAsync(player.StandardInput.BaseStream);
            player.StandardInput.Close();
            await player.WaitForExitAsync();
            await download.WaitForExitAsync();
            if (download.ExitCode != 0) throw new IOException((await error).Trim().Split('\n')[^1]);
            if (player.ExitCode != 0) throw new IOException($"mpv: exit code {player.ExitCode}");
        });
    }

    static Process Start(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, StandardInputEncoding = new System.Text.UTF8Encoding(false),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        psi.Environment["PYTHONUTF8"] = "1"; // gtts-cli reads its input in the code page of Windows without this
        return Process.Start(psi)!;
    }

    public override void Stop()
    {
        base.Stop();
        try { _gtts?.Kill(entireProcessTree: true); } catch (Exception) { }
    }

    public override void Cleanup()
    {
        base.Cleanup();
        _gtts?.Dispose();
        _gtts = null;
    }
}

sealed class PicoSpeaker(List<string> args) : Speaker
{
    string? _wav;
    public override string Name => "pico2wave";

    public override void Speak(string text)
    {
        _wav = Path.Combine(Path.GetTempPath(), $"folio-{Guid.NewGuid():N}.wav");
        var gen = new ProcessStartInfo("pico2wave") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) gen.ArgumentList.Add(a);
        gen.ArgumentList.Add("-w");
        gen.ArgumentList.Add(_wav);
        gen.ArgumentList.Add(text);
        using (var p = Process.Start(gen)) p?.WaitForExit();
        var play = new ProcessStartInfo("play") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        play.ArgumentList.Add(_wav);
        Proc = Process.Start(play);
    }

    public override void Cleanup()
    {
        base.Cleanup();
        if (_wav != null) try { File.Delete(_wav); } catch (IOException) { }
    }
}
