using System.Text.RegularExpressions;
using Folio.Reading;
using Folio.Text;

namespace Folio.Tests;

public class ReaderTests
{
    static List<SearchHit> Find(string html, string pattern, int width) =>
        TextSearch.FindAll(Layout.Build(HtmlToDocument.Parse(html), width).Lines, new Regex(pattern, RegexOptions.IgnoreCase));

    [Fact]
    public void Search_finds_a_phrase_that_wraps()
    {
        var hit = Assert.Single(Find("<p>one two three four</p>", "two three", 8));
        Assert.Equal([(0, 4, 3), (1, 0, 5)], hit.Parts);
    }

    [Fact]
    public void Search_does_not_join_paragraphs() => Assert.Empty(Find("<p>one</p><p>two</p>", "one two", 20));

    [Fact]
    public void Search_finds_a_word_split_at_a_soft_hyphen()
    {
        var hit = Assert.Single(Find("<p>eine Donau&shy;dampf&shy;schiff</p>", "Donaudampfschiff", 12));
        Assert.Equal(2, hit.Parts.Count);
    }

    [Theory]
    [InlineData("<p>{0}</p>")]
    [InlineData("<h1>{0}</h1>")]
    public void Search_finds_text_without_spaces_that_wraps(string format)
    {
        var hit = Assert.Single(Find(string.Format(format, "一二三四五六七八九十天地玄黄"), "九十天地", 20)); // 10 characters per line
        Assert.Equal(2, hit.Parts.Count);
    }

    [Fact]
    public void Search_knows_a_split_word_from_a_hyphen_before_a_space()
    {
        Assert.Single(Find("<p>a well-known fact</p>", "well-known", 8));
        Assert.Single(Find("<p>the pre- and post</p>", "pre- and", 8));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(30, 0)]  // the first page ends here
    [InlineData(40, 1)]
    [InlineData(65, 4)]  // inside a line: the line belongs to the page
    [InlineData(100, 6)] // the last page is full
    [InlineData(999, 6)]
    public void Page_that_reached_the_total(long letters, int row)
    {
        var prefix = Enumerable.Range(0, 11).Select(i => i * 10L).ToArray(); // 10 lines with 10 letters
        Assert.Equal(row, ReaderView.PageTop(prefix, letters, page: 4));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, ".jpg")]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, ".png")]
    [InlineData(new byte[] { (byte)'M', (byte)'Z', 0x90, 0 }, null)]           // a program
    [InlineData(new byte[] { (byte)'<', (byte)'s', (byte)'v', (byte)'g' }, null)] // can hold scripts
    [InlineData(new byte[0], null)]
    public void Only_real_pictures_are_opened(byte[] data, string? ext) => Assert.Equal(ext, External.ImageExtension(data));

    [Fact]
    public void A_bitmap_needs_more_than_its_two_letters()
    {
        Assert.Equal(".bmp", External.ImageExtension(Convert.FromHexString("424D00000000000000003600000028000000")));
        Assert.Null(External.ImageExtension("BM & start calc.exe & rem padding"u8));
    }

    [Fact]
    public void Google_speech_goes_to_mpv_and_a_failure_is_an_error()
    {
        if (!OperatingSystem.IsWindows()) return; // the two programs are batch files here
        var dir = Directory.CreateTempSubdirectory("folio-tts").FullName;
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            File.WriteAllText(Path.Combine(dir, "gtts-cli.cmd"), "@echo %*>\"%~dp0args.txt\"\r\n@findstr \"^\"");
            File.WriteAllText(Path.Combine(dir, "mpv.cmd"), "@findstr \"^\">\"%~dp0played.txt\"");
            Environment.SetEnvironmentVariable("PATH", dir + Path.PathSeparator + path);
            var speaker = Speaker.Create(new() { PreferredTTSEngine = "gtts-mpv" }, "be-BY")!;
            Assert.Equal("gtts-mpv", speaker.Name);
            Speak("Größe, Кит\n");
            Assert.Equal("Größe, Кит", File.ReadAllText(Path.Combine(dir, "played.txt")).Trim());
            Assert.Equal("-l ru -", File.ReadAllText(Path.Combine(dir, "args.txt")).Trim());

            File.WriteAllText(Path.Combine(dir, "gtts-cli.cmd"), "@echo Error: no network>&2\r\n@exit /b 1");
            Speak("\n. \n"); // nothing to say, so gtts-cli does not start
            Assert.Equal("Error: no network", Assert.Throws<IOException>(() => Speak(new string('a', 100_000))).Message); // too long for the pipe, so the write fails too

            void Speak(string text)
            {
                speaker.Speak(text);
                try { Assert.True(SpinWait.SpinUntil(() => speaker.IsDone, 20_000)); }
                finally { speaker.Stop(); speaker.Cleanup(); }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("be", "be")]
    [InlineData("de-DE", "de")]
    [InlineData("", "")]
    [InlineData("'; calc", "")] // goes into a PowerShell script
    public void Speech_language(string tag, string expected) => Assert.Equal(expected, Speaker.TwoLetter(tag));

    [Theory]
    [InlineData("89abcd")]
    [InlineData("7 9")] // the second row starts with a space of the code
    public void Search_finds_text_over_a_wrapped_code_line(string find)
    {
        var html = find == "7 9" ? "<pre>abcdefghijklm7 9</pre>" : "<pre>  0123456789abcdef</pre>";
        var hit = Assert.Single(Find(html, find, 20));
        Assert.Equal(2, hit.Parts.Count);
        Assert.Equal(Layout.CodePad, hit.Parts[1].Col);
    }
}
