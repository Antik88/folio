using Folio.Browser;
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
            Assert.True(cfg.ReaderKeys.Is("ScrollDown", new Key("n")));
        }
        Assert.Equal(old, File.ReadAllText(File_("config.old.json")));
    }

    [Fact]
    public void Reader_settings_move_from_config_json_to_reader_json()
    {
        File.WriteAllText(File_("config.json"), """{ "DefaultTextWidth": 66, "SeamlessBetweenChapters": false, "TTSEngineArgs": ["-v"], "CoverHeight": 9 }""");
        for (int i = 0; i < 2; i++)
        {
            var cfg = Config.Load(_dir);
            Assert.Equal(66, cfg.Reader.DefaultTextWidth);
            Assert.False(cfg.Reader.SeamlessBetweenChapters);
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
    [InlineData("keys.json", """{ "Reader": { "NextMatch": "n", "Help": "<C-?>" } }""")]
    [InlineData("keys.json", """{ "Prompt": { "Accept": "gg" } }""")]
    [InlineData("keys.json", """{ "Reader": 5 }""")]
    [InlineData("keys.json", """{ "Commands": { "<C-?>": "trans {word}" } }""")]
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
        File.WriteAllText(File_("keys.json"), """{ "Reader": { "Library": "R", "ScrollDown": "n" }, "Library": { "Rescan": "r", "Down": "e", "Top": "g" } }""");
        var cfg = Config.Load(_dir);
        Assert.Equal("<C-r>", cfg.KeyBindings.Library["Rescan"]);
        Assert.Equal("e <Down> <C-n> <C-e>", cfg.KeyBindings.Library["Down"]);
        Assert.Equal("gg <Home>", cfg.KeyBindings.Library["Top"]);
        Assert.False(cfg.KeyBindings.Reader.ContainsKey("Library"));
        Assert.True(cfg.ReaderKeys.Is("ResetProgress", new Key("R")) && cfg.ReaderKeys.Is("ScrollDown", new Key("n")) && cfg.ReaderKeys.Is("ScrollDown", new Key("<Down>")));

        // later the user may choose "r" again
        File.WriteAllText(File_("keys.json"), File.ReadAllText(File_("keys.json")).Replace("<C-r>", "r"));
        Assert.Equal("r", Config.Load(_dir).KeyBindings.Library["Rescan"]);
    }

    [Fact]
    public void Keys_can_be_changed_added_and_switched_off()
    {
        var map = new Keymap(Keymap.Library, new() { ["Down"] = "k <Space>", ["Up"] = "j", ["Quit"] = "x <c-q>", ["Sort"] = "" });
        Assert.Equal("Down", map.ActionOf(new Key("k")));
        Assert.Equal("Down", map.ActionOf(new Key(" "))); // the user's key wins over the default of PageDown
        Assert.Equal("Up", map.ActionOf(new Key("j")));
        Assert.Equal("Quit", map.ActionOf(new Key("<C-q>")));
        Assert.Null(map.ActionOf(new Key("q")));
        Assert.Null(map.ActionOf(new Key("<Down>"))); // not in the user's list
        Assert.Null(map.ActionOf(new Key("s")));
        Assert.Equal("Open", map.ActionOf(new Key("<Enter>")));
        Assert.Equal("PageUp", map.ActionOf(Keymap.Do("PageUp")));
    }

    [Fact]
    public void A_command_wins_over_the_other_actions_of_its_key()
    {
        File.WriteAllText(File_("keys.json"), """{ "Reader": { "ScrollDown": "x" }, "Commands": { "gt": "one", "x <F5>": "two", "z": "" } }""");
        var keys = Config.Load(_dir).ReaderKeys;
        keys.Feed(new Key("g"));
        Assert.Equal("$gt", keys.ActionOf(keys.Feed(new Key("t"))));
        Assert.Equal("$x <F5>", keys.ActionOf(new Key("x")));
        Assert.Equal("$x <F5>", keys.ActionOf(new Key("<F5>")));
        Assert.Null(keys.ActionOf(new Key("z")));
        Assert.Equal("BeginningOfCh", keys.ActionOf(new Key("<Home>")));
    }

    [Fact]
    public void An_old_config_does_not_scan_html_files()
    {
        File.WriteAllText(File_("config.json"), """{ "ScanIgnore": ["txt"] }""");
        Assert.Equal(["txt", "html", "htm"], Config.Load(_dir).Setting.ScanIgnore);
        // later the user may remove them
        File.WriteAllText(File_("config.json"), """{ "ScanIgnore": ["txt"], "Converters": {} }""");
        Assert.Equal(["txt"], Config.Load(_dir).Setting.ScanIgnore);
    }

    [Fact]
    public void Keys_pressed_one_after_another()
    {
        var map = new Keymap(Keymap.Library, new() { ["Top"] = "gg", ["Sort"] = "gs" });
        Assert.Equal(Key.None, map.Feed(new Key("g")));
        Assert.Equal("g", map.Pending);
        Assert.Equal("Top", map.ActionOf(map.Feed(new Key("g"))));
        map.Feed(new Key("g"));
        Assert.Equal("Sort", map.ActionOf(map.Feed(new Key("s"))));
        map.Feed(new Key("g"));
        Assert.Equal(Key.None, map.Feed(new Key("q"))); // a wrong sequence does nothing
        Assert.Equal("Quit", map.ActionOf(map.Feed(new Key("q"))));
        Assert.Equal("gs", map.KeysOf("Sort"));
    }

    [Fact]
    public void There_is_always_a_key_to_leave()
    {
        Assert.True(new Keymap(Keymap.Reader, new() { ["Quit"] = "" }).Is("Quit", new Key("<C-c>")));
        Assert.True(new Keymap(Keymap.Library, new() { ["Quit"] = "", ["Down"] = "<C-c>" }).Is("Quit", new Key("<C-c>")));
        Assert.True(new Keymap(Keymap.Prompt, new() { ["Accept"] = "" }).Is("Accept", new Key("<Enter>")));
    }

    [Fact]
    public void Default_keys_do_not_collide()
    {
        foreach (var defaults in new[] { Keymap.Reader, Keymap.Library, Keymap.Windows, Keymap.Prompt })
        {
            var map = new Keymap(defaults, new());
            Assert.All(defaults, d => Assert.Equal(d.Default, map.KeysOf(d.Action)));
        }
    }

    [Fact]
    public void A_choice_made_in_the_app_changes_only_its_own_value()
    {
        var cfg = Config.Load(_dir);
        // the user edits the file while folio runs
        File.WriteAllText(File_("config.json"), File.ReadAllText(File_("config.json")).Replace("\"CoverHeight\": 16", "\"CoverHeight\": 9"));
        cfg.Remember(Config.MainFile, nameof(Settings.LibrarySort), "title");
        cfg.Remember(Config.MainFile, nameof(Settings.Covers), false);
        cfg.Remember(Config.ThemeFile, nameof(ThemeConfig.Start), "dark");
        var theme = File.ReadAllText(File_("theme.json"));
        cfg = Config.Load(_dir);
        Assert.Equal(("title", false, 9), (cfg.Setting.LibrarySort, cfg.Setting.Covers, cfg.Setting.CoverHeight));
        Assert.Equal("dark", cfg.Theme.Start);
        Assert.Equal(theme, File.ReadAllText(File_("theme.json"))); // the same layout as at the start

        File.WriteAllText(File_("config.json"), "{ \"half");
        cfg.Remember(Config.MainFile, nameof(Settings.LibrarySort), "added");
        Assert.Equal("{ \"half", File.ReadAllText(File_("config.json")));
    }

    [Fact]
    public void The_settings_page_changes_every_kind_of_value()
    {
        var cfg = Config.Load(_dir);
        SettingsView.Row Row(string label) => SettingsView.Rows(cfg).Single(r => r.Label == label && !r.Add);
        void Type(string label, string text) { var r = Row(label); cfg.Change(r.File, r.Path, SettingsView.Parse(r, text)); }

        Type("DailyGoalMinutes", "45");
        Type("FinishedThreshold", "0.9");
        Type("Covers", "false");
        Type("ScanIgnore", "txt, md");
        Type("TTSEngineArgs", """["a,b"]""");
        Type("Reader.dark.Background", "17");
        Type("Reader.light.Background", "#ff0000");
        Type("Library.Down", "e <Down>");
        cfg.Change(Config.MainFile, ["Converters", "odt"], "pandoc {file}");
        foreach (var c in new[] { cfg, Config.Load(_dir) })
        {
            Assert.Equal((45, 0.9, false), (c.Tracker.DailyGoalMinutes, c.Tracker.FinishedThreshold, c.Setting.Covers));
            Assert.Equal(["txt", "md"], c.Setting.ScanIgnore);
            Assert.Equal(["a,b"], c.Reader.TTSEngineArgs);
            Assert.Equal([-1, 17, Style.Rgb(255, 0, 0)], c.Theme.Reader.Select(t => t.Background.Value));
            Assert.True(c.LibraryKeys.Is("Down", new Key("e")));
            Assert.Equal("pandoc {file}", c.Setting.Converters!["odt"]);
        }
        Assert.Contains("\"DailyGoalMinutes\": 45", File.ReadAllText(File_("tracker.json"))); // a number, not a text
        Assert.Equal(("txt, md", """["a,b"]"""), (SettingsView.Show(Row("ScanIgnore").Value), SettingsView.Show(Row("TTSEngineArgs").Value)));
        Type("Converters.odt", "");
        Assert.Empty(Config.Load(_dir).Setting.Converters!);

        // every row with choices has its value among them
        Assert.All(SettingsView.Rows(cfg), r => Assert.True(SettingsView.Choices(r, cfg) is not { } c || c.Contains(SettingsView.Show(r.Value)), r.Label));
    }

    [Theory]
    [InlineData("tracker.json", "DailyGoalMinutes", "much")]
    [InlineData("tracker.json", "DailyGoalMinutes", "")]
    [InlineData("theme.json", "Library.Accent", "blue-ish")]
    [InlineData("theme.json", "Library.Accent", "256")]
    [InlineData("keys.json", "Library.Down", "<C-?>")]
    [InlineData("keys.json", "Commands.<C-?>", "trans {word}")]
    public void The_settings_page_does_not_save_a_wrong_value(string file, string path, string text)
    {
        var cfg = Config.Load(_dir);
        var before = File.ReadAllText(File_(file));
        var e = Assert.Throws<InvalidDataException>(() => cfg.Change(file, path.Split('.'), text));
        Assert.DoesNotContain("System.", e.Message);
        Assert.Equal(before, File.ReadAllText(File_(file)));
        Assert.Equal(20, cfg.Tracker.DailyGoalMinutes);
    }

    [Fact]
    public void Themes_without_a_code_color_get_one_that_fits()
    {
        File.WriteAllText(File_("theme.json"), """{ "Reader": [ { "Name": "default" }, { "Name": "dark", "Background": 235, "Foreground": 252 }, { "Name": "sepia", "Background": "#f4ecd8" }, { "Name": "own", "CodeBackground": 17 }, { "Name": "off", "CodeBackground": "default" } ] }""");
        for (int i = 0; i < 2; i++) // the second start reads the values that the first one wrote
        {
            var t = Config.Load(_dir).Theme.Reader;
            Assert.Equal([Style.Rgb(59, 59, 59), Style.Rgb(59, 59, 59), Style.Rgb(220, 213, 195), 17, -1], t.Select(x => x.CodeBackground.Value));
            Assert.Equal([252, 252, 238, 252, -1], t.Select(x => x.CodeForeground.Value)); // readable on the panel
            Assert.Equal([176, 176, 90, 176, 176], t.Select(x => x.CodeKeyword.Value));
        }
        Assert.Contains("\"CodeBackground\": \"#3b3b3b\"", File.ReadAllText(File_("theme.json")));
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
