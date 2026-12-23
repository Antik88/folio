using Folio.Data;
using Folio.Tui;

namespace Folio.Tests;

public sealed class ConfigTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("folio-config-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    string File_(string name) => Path.Combine(_dir, name);

    [Fact]
    public void First_start_writes_one_file_per_topic()
    {
        Config.Load(_dir);
        Assert.All(Config.Files, f => Assert.True(File.Exists(File_(f)), f));
        Assert.Contains("\"<C-u>\"", File.ReadAllText(File_("keys.json")));
        var before = Config.Files.Select(f => File.ReadAllText(File_(f))).ToList();
        Config.Load(_dir);
        Assert.Equal(before, Config.Files.Select(f => File.ReadAllText(File_(f))));
    }

    [Fact]
    public void User_values_are_kept_and_missing_ones_added()
    {
        File.WriteAllText(File_("theme.json"), """{ "Start": "sepia", "Reader": [ { "Name": "sepia", "Background": "#f4ecd8", "Foreground": 94 } ] }""");
        File.WriteAllText(File_("tracker.json"), """{ "DailyGoalMinutes": 45, "WeekStart": "Sunday" }""");
        var cfg = Config.Load(_dir);
        var sepia = Assert.Single(cfg.Theme.Reader);
        Assert.Equal(Style.Rgb(0xf4, 0xec, 0xd8), sepia.Background.Value);
        Assert.Equal(94, sepia.Foreground.Value);
        Assert.Equal(45, cfg.Tracker.DailyGoalMinutes);
        Assert.Equal(DayOfWeek.Sunday, cfg.Tracker.WeekStart);
        Assert.Contains("#f4ecd8", File.ReadAllText(File_("theme.json")));
        Assert.Contains("IdleMinutes", File.ReadAllText(File_("tracker.json")));
    }

    [Fact]
    public void The_old_single_file_is_split_and_backed_up()
    {
        const string old = """{ "Setting": { "DefaultTextWidth": 66, "ColorTheme": 1, "DarkColorFG": 250, "IdleMinutes": 3, "MouseSupport": false }, "Keymap": { "ScrollDown": "n" } }""";
        File.WriteAllText(File_("config.json"), old);
        for (int i = 0; i < 2; i++) // the second start reads the new files
        {
            var cfg = Config.Load(_dir);
            Assert.Equal(66, cfg.Reader.DefaultTextWidth);
            Assert.Equal("dark", cfg.Theme.Start);
            Assert.Equal(250, cfg.Theme.Reader[1].Foreground.Value);
            Assert.Equal(3, cfg.Tracker.IdleMinutes);
            Assert.True(cfg.Keys.Is("ScrollDown", new Key("n")));
        }
        Assert.Equal(old, File.ReadAllText(File_("config.old.json")));
    }

    [Fact]
    public void Reader_settings_move_from_config_json_to_reader_json()
    {
        File.WriteAllText(File_("config.json"), """{ "DefaultTextWidth": 66, "SeamlessBetweenChapters": true, "TTSEngineArgs": ["-v"], "CoverHeight": 9 }""");
        for (int i = 0; i < 2; i++)
        {
            var cfg = Config.Load(_dir);
            Assert.Equal(66, cfg.Reader.DefaultTextWidth);
            Assert.True(cfg.Reader.SeamlessBetweenChapters);
            Assert.Equal(["-v"], cfg.Reader.TTSEngineArgs);
            Assert.True(cfg.Reader.ParagraphGap);
            Assert.Equal(9, cfg.Setting.CoverHeight);
        }
        Assert.DoesNotContain("DefaultTextWidth", File.ReadAllText(File_("config.json")));
        Assert.Contains("\"HeadingAlign\": \"Center\"", File.ReadAllText(File_("reader.json")));
    }

    [Theory]
    [InlineData("reader.json", """{ "HeadingAlign": "middle" }""")]
    [InlineData("config.json", """{ "DefaultTextWidth": "wide" }""")]
    [InlineData("theme.json", """{ "Library": { "Accent": "blue-ish" } }""")]
    [InlineData("config.json", "{ broken")]
    [InlineData("keys.json", """{ "Reader": 5 }""")]
    public void A_bad_file_is_named_and_not_overwritten(string file, string text)
    {
        File.WriteAllText(File_(file), text);
        var e = Assert.Throws<InvalidDataException>(() => Config.Load(_dir));
        Assert.Contains(file, e.Message);
        Assert.Equal(text, File.ReadAllText(File_(file)));
    }

    [Fact]
    public void Old_default_keys_make_room_for_the_resets()
    {
        File.WriteAllText(File_("keys.json"), """{ "Reader": { "Library": "R", "ScrollDown": "n" }, "Library": { "Rescan": "r", "Down": "e" } }""");
        var cfg = Config.Load(_dir);
        Assert.Equal("<C-r>", cfg.KeyBindings.Library["Rescan"]);
        Assert.Equal("e", cfg.KeyBindings.Library["Down"]);
        Assert.False(cfg.KeyBindings.Reader.ContainsKey("Library"));
        Assert.True(cfg.Keys.Is("ResetProgress", new Key("R")) && cfg.Keys.Is("ScrollDown", new Key("n")));

        // later the user may choose "r" again
        File.WriteAllText(File_("keys.json"), File.ReadAllText(File_("keys.json")).Replace("<C-r>", "r"));
        Assert.Equal("r", Config.Load(_dir).KeyBindings.Library["Rescan"]);
    }

    [Fact]
    public void Library_keys_can_be_changed()
    {
        var map = new LibraryKeymap(new() { ["Down"] = "k", ["Up"] = "j", ["Quit"] = "x <C-q>", ["Open"] = "l" });
        Assert.Equal("j", map.Translate("k"));
        Assert.Equal("k", map.Translate("j"));
        Assert.Equal("q", map.Translate("<C-q>"));
        Assert.Equal("", map.Translate("q"));
        Assert.Equal("l", map.Translate("l"));
        Assert.Equal("<Enter>", map.Translate("<Enter>"));
    }

    [Fact]
    public void Themes_without_a_code_color_get_one_that_fits()
    {
        File.WriteAllText(File_("theme.json"), """{ "Reader": [ { "Name": "default" }, { "Name": "dark", "Background": 235, "Foreground": 252 }, { "Name": "sepia", "Background": "#f4ecd8" }, { "Name": "own", "Code": 17 }, { "Name": "off", "Code": "default" } ] }""");
        for (int i = 0; i < 2; i++) // the second start reads the values that the first one wrote
        {
            var t = Config.Load(_dir).Theme.Reader;
            Assert.Equal([Style.Rgb(59, 59, 59), Style.Rgb(59, 59, 59), Style.Rgb(220, 213, 195), 17, -1], t.Select(x => x.Code.Value));
            Assert.Equal([252, 252, 238, 252, -1], t.Select(x => x.CodeForeground())); // readable on the panel
        }
        Assert.Contains("\"Code\": \"#3b3b3b\"", File.ReadAllText(File_("theme.json")));
    }

    [Theory]
    [InlineData(0, 0x000000)]
    [InlineData(7, 0xC0C0C0)]
    [InlineData(8, 0x808080)]
    [InlineData(9, 0xFF0000)]
    [InlineData(67, 0x5F87AF)]
    [InlineData(253, 0xDADADA)]
    public void Palette_colors_have_an_rgb_value(int color, int rgb) =>
        Assert.Equal((rgb >> 16, (rgb >> 8) & 0xFF, rgb & 0xFF), Style.ToRgb(color));
}
