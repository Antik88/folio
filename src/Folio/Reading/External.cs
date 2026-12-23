using System.Diagnostics;
using System.Text;
using Folio.Data;

namespace Folio.Reading;

/// <summary>Image viewer, dictionary and text-to-speech programs.</summary>
public static class External
{
    static readonly string[] ViewerPresets = ["feh", "imv", "gio", "gnome-open", "gvfs-open", "xdg-open", "kde-open", "firefox"];
    static readonly string[] DictPresets = ["wkdict", "sdcv", "dict"];

    public static string? Which(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        if (Path.IsPathRooted(cmd)) return File.Exists(cmd) ? cmd : null;
        var exts = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';').Prepend("")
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
        : d.StartsWith("BM"u8) ? ".bmp"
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
        var parts = client.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var psi = new ProcessStartInfo(parts[0])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in parts.Skip(1)) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(word);
        try
        {
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            var output = outTask.Result;
            return err.Length == 0 ? (true, output) : (false, err);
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
    public bool IsDone => Proc == null || Proc.HasExited;

    public void Stop()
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
