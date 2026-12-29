using System.Net;
using System.Text;
using System.Text.Json;
using Folio.Reading;

namespace Folio.Tests;

/// <summary>The add-on gtts with a local server in place of Google, and without sound.</summary>
public sealed class SpeechTests : IDisposable
{
    readonly HttpListener _server = new();
    readonly string _url;
    readonly List<string> _voices = [];
    readonly List<string> _files = [];
    string _played = "";
    HttpStatusCode _status = HttpStatusCode.OK;

    /// <summary>The "sound" is the text, so a test can read what folio plays.</summary>
    public SpeechTests()
    {
        int port;
        using (var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }
        _url = $"http://localhost:{port}";
        _server.Prefixes.Add(_url + "/");
        _server.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await _server.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                var form = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
                var call = JsonDocument.Parse(WebUtility.UrlDecode(form["f.req=".Length..])).RootElement[0][0][1].GetString()!;
                var (text, voice) = (JsonDocument.Parse(call).RootElement[0].GetString()!, JsonDocument.Parse(call).RootElement[1].GetString()!);
                lock (_voices) _voices.Add(voice);
                var sound = voice == "xx" || text.Length > 200 ? "null" : JsonSerializer.Serialize($"[\"{Convert.ToBase64String(Encoding.UTF8.GetBytes(text + "|"))}\"]").Replace("\\u0022", "\\\"");
                c.Response.StatusCode = (int)_status;
                c.Response.Close(Encoding.UTF8.GetBytes($")]}}'\n\n[[\"wrb.fr\",\"jQ1olc\",{sound},null,null,[3],\"generic\"]]"), true);
            }
        });
    }

    public void Dispose() => _server.Close();

    void Speak(string text, string language, params string[] args)
    {
        var speaker = new GttsSpeaker([.. args], language, _url, (file, _) =>
        {
            _files.Add(file);
            _played = File.ReadAllText(file);
        });
        speaker.Speak(text);
        Assert.True(SpinWait.SpinUntil(() => speaker.IsDone, 20_000));
    }

    [Fact]
    public void Plays_the_parts_of_a_page_in_order()
    {
        var sentences = Enumerable.Range(1, 30).Select(i => $"Größe \"{i}\" & Кит kostet 3.14 Euro.").ToList();
        Speak(string.Join("\n", sentences) + "\n. \n", "de");
        Assert.Equal(string.Join(" ", sentences) + " .", _played.Replace("|", " ").Trim());
        Assert.InRange(_voices.Count, 5, 8);
        Assert.All(_voices, v => Assert.Equal("de", v));
        Assert.False(File.Exists(Assert.Single(_files)));

        Speak("\n. \n", "de"); // only a picture on the page
        Assert.Single(_files);
    }

    [Theory]
    [InlineData("be", "ru")]
    [InlineData("nb", "no")]
    [InlineData("", "en")]
    [InlineData("de", "uk", "-l", "uk")]
    [InlineData("de", "de", "Microsoft Irina Desktop", "1")] // for the voices of Windows
    public void Voice(string language, string voice, params string[] args)
    {
        Speak("text", language, args);
        Assert.Equal([voice], _voices);
    }

    [Fact]
    public void No_sound_is_an_error_and_not_the_end_of_the_page()
    {
        Assert.Contains("no speech for the language \"xx\"", Assert.Throws<IOException>(() => Speak("text", "xx")).Message);
        _status = HttpStatusCode.TooManyRequests;
        Assert.Contains("429", Assert.Throws<HttpRequestException>(() => Speak("text", "de")).Message);
        Assert.Empty(_files);
    }

    [Fact]
    public void Splits_at_a_sentence_then_a_comma_then_a_space()
    {
        string a = new('a', 90), b = new('b', 90), c = new('c', 90);
        Assert.Equal([$"{a}.", $"{b}, {c}"], GttsSpeaker.Split($"{a}. {b}, {c}"));
        Assert.Equal([$"{a} {b},", c], GttsSpeaker.Split($"{a} {b}, {c}"));
        Assert.Equal([$"{a} {b}", c], GttsSpeaker.Split($"{a} {b} {c}"));
        Assert.Equal([200, 50], GttsSpeaker.Split(new string('x', 250)).Select(p => p.Length));
        Assert.Equal([199, 3], GttsSpeaker.Split(new string('x', 199) + "😀y").Select(p => p.Length)); // not in the middle of a character
    }

    [Fact]
    public void The_reader_gets_it_from_the_add_on() =>
        Assert.Equal("gtts", Speaker.Create(new() { PreferredTTSEngine = "gtts" }, "de-DE")!.Name);
}
