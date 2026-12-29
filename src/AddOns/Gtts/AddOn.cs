using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Folio.Reading;

namespace Folio;

sealed class AddOn : ISpeech
{
    public Speaker Create(List<string> args, string language) => new GttsSpeaker(args, language);
}

/// <summary>
/// The voices of Google Translate, which gTTS uses too. It is not an official service, so it can change.
/// <paramref name="server"/> and <paramref name="play"/> are for the tests.
/// </summary>
public sealed class GttsSpeaker(List<string> args, string language, string server = "https://translate.google.com", Action<string, CancellationToken>? play = null) : Speaker
{
    /// <summary>Google sends nothing for a longer text.</summary>
    const int Longest = 200;

    static readonly HttpClient Http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 6 }) { Timeout = TimeSpan.FromSeconds(30) };

    CancellationTokenSource _stop = new();
    Task _playing = Task.CompletedTask;
    public override string Name => "gtts";

    /// <summary>Throws if there was no sound: without a network the page would be "done" at once, and folio would turn all pages.</summary>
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
        var parts = Split(text).Where(p => p.Any(char.IsLetterOrDigit)).ToList(); // Google sends nothing for the others
        if (parts.Count == 0) return;
        var player = play ?? Player();
        var voice = Voice(text);
        var stop = (_stop = new()).Token;
        _playing = Task.Run(async () =>
        {
            var sound = await Task.WhenAll(parts.Select(p => Load(p, voice, stop)));
            var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mp3");
            try
            {
                File.WriteAllBytes(file, [.. sound.SelectMany(s => s)]); // MP3 files one after another are an MP3 file
                player(file, stop);
            }
            finally { File.Delete(file); }
        });
    }

    public override void Stop()
    {
        _stop.Cancel();
        try { _playing.Wait(2000); } // it deletes its file
        catch (AggregateException) { }
    }

    string Voice(string text) => (args.LastOrDefault(a => Regex.IsMatch(a, "^[a-z]{2,3}(-[A-Za-z]+)?$")) ?? language) switch
    {
        "" => text.Any(c => c is >= '\u0400' and <= '\u04FF') ? "ru" : "en",
        "be" => "ru", // Google has no Belarusian voice
        "he" => "iw",
        "nb" or "nn" => "no",
        var code => code,
    };

    async Task<byte[]> Load(string text, string voice, CancellationToken stop)
    {
        var call = JsonSerializer.Serialize(new[] { text, voice, null, "null" });
        var body = JsonSerializer.Serialize(new[] { new[] { new[] { "jQ1olc", call, null, "generic" } } });
        using var form = new FormUrlEncodedContent([new("f.req", body)]);
        using var reply = await Http.PostAsync(server + "/_/TranslateWebserverUi/data/batchexecute", form, stop);
        reply.EnsureSuccessStatusCode();
        var sound = Regex.Match(await reply.Content.ReadAsStringAsync(stop), """jQ1olc","\[\\"([^\\"]+)""");
        return sound.Success ? Convert.FromBase64String(sound.Groups[1].Value) : throw new IOException($"Google sent no speech for the language \"{voice}\"");
    }

    /// <summary>Parts that Google accepts. They end with a sentence if possible, then at a comma or a space.</summary>
    public static IEnumerable<string> Split(string text)
    {
        text = Regex.Replace(text, @"\s+", " ").Trim();
        while (text.Length > Longest)
        {
            int cut = Last(".!?…", "。！？") is > 0 and var sentence ? sentence
                : Last(",;:", "，、；：") is > 0 and var comma ? comma
                : text.LastIndexOf(' ', Longest) is > 0 and var space ? space
                : char.IsLowSurrogate(text[Longest]) ? Longest - 1 : Longest;
            yield return text[..cut];
            text = text[cut..].TrimStart();
        }
        if (text.Length > 0) yield return text;

        // the signs in the first list end something only before a space: not in 3.14
        int Last(string beforeSpace, string always)
        {
            for (int i = Longest; i > 0; i--)
                if (always.Contains(text[i - 1]) || text[i] == ' ' && beforeSpace.Contains(text[i - 1])) return i;
            return 0;
        }
    }

    // --------------------------------------------------------------- player
    static Action<string, CancellationToken> Player()
    {
        if (OperatingSystem.IsWindows()) return PlayOnWindows;
        (string Program, string[] Args)[] players =
            [("afplay", []), ("mpv", ["--no-terminal", "--no-video"]), ("ffplay", ["-nodisp", "-autoexit", "-loglevel", "quiet"]), ("mpg123", ["-q"])];
        var (program, options) = players.FirstOrDefault(p => External.Which(p.Program) != null);
        if (program == null) throw new IOException("install mpv, ffplay or mpg123 to play the voices of Google");
        return (file, stop) =>
        {
            using var p = Process.Start(new ProcessStartInfo(program, [.. options, file]) { RedirectStandardInput = true })!; // the keys are for folio
            using var kill = stop.Register(() => p.Kill(entireProcessTree: true));
            p.WaitForExit();
            if (p.ExitCode != 0 && !stop.IsCancellationRequested) throw new IOException($"{program}: exit code {p.ExitCode}");
        };
    }

    /// <summary>The MP3 player of Windows. It works only in an STA thread, and only the thread that opened a file can use it.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static void PlayOnWindows(string file, CancellationToken stop)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Mci($"open \"{file}\" type mpegvideo alias folio");
                try
                {
                    Mci("play folio");
                    while (!stop.IsCancellationRequested && Mci("status folio mode") == "playing") Thread.Sleep(30);
                }
                finally { Mci("close folio"); }
            }
            catch (IOException e) { error = e; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw error;
    }

    static string Mci(string command)
    {
        var text = new char[256];
        int code = mciSendString(command, text, text.Length, 0);
        if (code != 0) mciGetErrorString(code, text, text.Length);
        var result = new string(text).Split('\0')[0];
        return code == 0 ? result : throw new IOException($"Windows cannot play the sound: {result}");
    }

    [DllImport("winmm", CharSet = CharSet.Unicode)]
    static extern int mciSendString(string command, [Out] char[] result, int length, nint window);

    [DllImport("winmm", CharSet = CharSet.Unicode)]
    static extern bool mciGetErrorString(int code, [Out] char[] text, int length);
}
