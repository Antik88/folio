using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Folio.Data;

public static class AppPaths
{
    /// <summary>~/.folio (or ~/.config/folio when ~/.config exists, like epy); FOLIO_HOME overrides.</summary>
    public static string Root { get; } = FindRoot();

    static string FindRoot()
    {
        var env = Environment.GetEnvironmentVariable("FOLIO_HOME");
        string root;
        if (!string.IsNullOrWhiteSpace(env)) root = env;
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var config = Path.Combine(home, ".config");
            root = !OperatingSystem.IsWindows() && Directory.Exists(config) ? Path.Combine(config, "folio") : Path.Combine(home, ".folio");
        }
        Directory.CreateDirectory(root);
        return root;
    }

    public static string Database => Path.Combine(Root, "folio.db");
    public static string Covers => Path.Combine(Root, "covers");

    /// <summary>epy's data directory, if there is one.</summary>
    public static string? EpyDir
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var d in new[] { Path.Combine(home, ".config", "epy"), Path.Combine(home, ".epy") })
                if (File.Exists(Path.Combine(d, "states.db")) || File.Exists(Path.Combine(d, "configuration.json")))
                    return d;
            return null;
        }
    }

    public static string ShortPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
    }
}

public enum HeadingAlign { Center, Left }

/// <summary>reader.json: how the reader looks and behaves.</summary>
public sealed class ReaderSettings
{
    // ---- text
    /// <summary>Text width for books opened for the first time, and for the "=" key.</summary>
    public int DefaultTextWidth { get; set; } = 80;
    /// <summary>An empty line between paragraphs.</summary>
    public bool ParagraphGap { get; set; } = true;
    /// <summary>Spaces before the first line of a paragraph.</summary>
    public int ParagraphIndent { get; set; } = 0;
    public HeadingAlign HeadingAlign { get; set; } = HeadingAlign.Center;
    /// <summary>Shown at the end of each chapter; "" shows nothing.</summary>
    public string? ChapterEnd { get; set; } = "***";

    // ---- pages
    public bool StartWithDoubleSpread { get; set; } = false;
    /// <summary>Empty columns at the left and right edge in the two-column view, and between the columns.</summary>
    public int SpreadMargin { get; set; } = 10;
    public int SpreadGap { get; set; } = 7;
    /// <summary>Draw images inside the text; off shows only [IMAGE].</summary>
    public bool ImagesInText { get; set; } = true;
    public bool SeamlessBetweenChapters { get; set; } = false;
    /// <summary>Lines of the old page that stay visible after a page turn.</summary>
    public int PageOverlap { get; set; } = 0;
    public bool ShowProgressIndicator { get; set; } = true;
    /// <summary>Save the position this often while reading.</summary>
    public int AutosaveSeconds { get; set; } = 30;

    // ---- external programs
    public string DefaultViewer { get; set; } = "auto";
    public string DictionaryClient { get; set; } = "auto";
    public string? PreferredTTSEngine { get; set; }
    public List<string> TTSEngineArgs { get; set; } = new();
}

/// <summary>config.json: the library and the terminal.</summary>
public sealed class Settings
{
    // ---- library
    /// <summary>all, reading, unread or finished.</summary>
    public string LibraryFilter { get; set; } = "all";
    /// <summary>recent, title, author, progress or added.</summary>
    public string LibrarySort { get; set; } = "recent";
    public bool LibraryReverseSort { get; set; } = false;
    /// <summary>The details panel and its width.</summary>
    public bool ShowDetails { get; set; } = true;
    public int DetailsWidth { get; set; } = 42;
    /// <summary>Look for new books in the watched folders at start.</summary>
    public bool RescanOnStart { get; set; } = true;
    /// <summary>File types to skip in the watched folders; these files still open by their path.</summary>
    public List<string> ScanIgnore { get; set; } = ["txt", "md", "markdown"];
    /// <summary>Book covers in the details panel.</summary>
    public bool Covers { get; set; } = true;
    public int CoverHeight { get; set; } = 16;

    // ---- terminal
    /// <summary>Use the 256-colour palette instead of 24-bit colour.</summary>
    public bool Colors256 { get; set; } = false;
}

/// <summary>A colour in theme.json: "default", 0..255 (xterm palette) or "#rrggbb".</summary>
[JsonConverter(typeof(ThemeColorConverter))]
public readonly record struct ThemeColor(int Value)
{
    public static readonly ThemeColor Default = new(-1);
}

sealed class ThemeColorConverter : JsonConverter<ThemeColor>
{
    public override ThemeColor Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o)
    {
        if (r.TokenType == JsonTokenType.Number && r.TryGetInt32(out int n) && n is >= -1 and <= 255) return new(n);
        if (r.TokenType == JsonTokenType.String)
        {
            var s = r.GetString()!.Trim();
            if (s.Equals("default", StringComparison.OrdinalIgnoreCase)) return ThemeColor.Default;
            if (s.Length == 7 && s[0] == '#' && int.TryParse(s.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
                return new(Tui.Style.RgbFlag | rgb);
        }
        throw new JsonException("a colour is \"default\", a number from 0 to 255, or \"#rrggbb\"");
    }

    public override void Write(Utf8JsonWriter w, ThemeColor c, JsonSerializerOptions o)
    {
        if (c.Value < 0) w.WriteStringValue("default");
        else if ((c.Value & Tui.Style.RgbFlag) != 0) w.WriteStringValue($"#{c.Value & 0xFFFFFF:x6}");
        else w.WriteNumberValue(c.Value);
    }
}

public sealed class ReaderTheme
{
    public string Name { get; set; } = "";
    public ThemeColor Foreground { get; set; } = ThemeColor.Default;
    public ThemeColor Background { get; set; } = ThemeColor.Default;
    public ThemeColor Heading { get; set; } = ThemeColor.Default;

    ThemeColor? _code;
    /// <summary>Background of code. When it is not set: the theme's background, a little lighter or darker.</summary>
    public ThemeColor Code
    {
        get
        {
            if (_code is { } set) return set;
            // the terminal's own background is not known: dark, and CodeForeground makes the text fit
            var (r, g, b) = Tui.Style.ToRgb(Background.Value < 0 ? 235 : Background.Value);
            int to = Tui.Style.IsLight(Background.Value) ? 0 : 255;
            return new(Tui.Style.Rgb(r + (to - r) / 10, g + (to - g) / 10, b + (to - b) / 10));
        }
        set => _code = value;
    }

    /// <summary>The terminal's own text colour may be unreadable on <see cref="Code"/>, so choose one that is not.</summary>
    public int CodeForeground() =>
        Foreground.Value >= 0 || Code.Value < 0 ? Foreground.Value : Tui.Style.IsLight(Code.Value) ? 238 : 252;
}

public sealed class LibraryTheme
{
    public ThemeColor Foreground { get; set; } = ThemeColor.Default;
    public ThemeColor Background { get; set; } = ThemeColor.Default;
    public ThemeColor Accent { get; set; } = new(6);
    public ThemeColor Finished { get; set; } = new(2);
    public ThemeColor Reading { get; set; } = new(3);
    public ThemeColor Missing { get; set; } = new(1);
    public ThemeColor Muted { get; set; } = new(8);
    public ThemeColor HeaderForeground { get; set; } = new(0);
    public ThemeColor HeaderBackground { get; set; } = new(6);
}

public sealed class ThemeConfig
{
    public static List<ReaderTheme> BuiltIn() =>
    [
        new() { Name = "default" },
        new() { Name = "dark", Foreground = new(252), Background = new(235) },
        new() { Name = "light", Foreground = new(238), Background = new(253) },
    ];

    /// <summary>Name of the reader theme to start with; c cycles through the list.</summary>
    public string Start { get; set; } = "default";
    public List<ReaderTheme> Reader { get; set; } = BuiltIn();
    public LibraryTheme Library { get; set; } = new();
}

public sealed class TrackerConfig
{
    /// <summary>Reading minutes per day; 0 = no goal, any reading keeps the streak.</summary>
    public int DailyGoalMinutes { get; set; } = 20;
    /// <summary>Books to finish per year; 0 = no goal.</summary>
    public int YearlyGoalBooks { get; set; } = 0;
    public DayOfWeek WeekStart { get; set; } = DayOfWeek.Monday;
    public int CalendarWeeks { get; set; } = 26;
    /// <summary>A pause longer than this (no key pressed) does not count as reading time.</summary>
    public int IdleMinutes { get; set; } = 10;
    /// <summary>Shorter sessions are not recorded.</summary>
    public int MinSessionSeconds { get; set; } = 5;
    /// <summary>Progress from which a book counts as finished.</summary>
    public double FinishedThreshold { get; set; } = 0.99;
}

public sealed class KeysConfig
{
    public Dictionary<string, string> Reader { get; set; } = new();
    public Dictionary<string, string> Library { get; set; } = new();

    /// <summary>List every action, so that the file shows what can be changed.</summary>
    internal void Complete()
    {
        Reader ??= new();
        Library ??= new();
        // files from before ResetTotal have the old default keys, which now reset the progress
        Reader.Remove("Library"); // same as Quit
        if (!Library.ContainsKey("ResetTotal") && Library.GetValueOrDefault("Rescan") == "r") Library.Remove("Rescan");
        foreach (var (action, def) in Keymap.Defaults) Reader.TryAdd(action, def);
        foreach (var (action, def) in LibraryKeymap.Defaults) Library.TryAdd(action, def);
    }
}

/// <summary>Reader key bindings: action → keys. User keys come first, built-ins are added.</summary>
public sealed class Keymap
{
    public static readonly (string Action, string Default)[] Defaults =
    [
        ("ScrollUp", "k"), ("ScrollDown", "j"), ("PageUp", "h"), ("PageDown", "l"),
        ("HalfScreenUp", "<C-u>"), ("HalfScreenDown", "<C-d>"),
        ("NextChapter", "L"), ("PrevChapter", "H"), ("BeginningOfCh", "g"), ("EndOfCh", "G"),
        ("Shrink", "-"), ("Enlarge", "+"), ("SetWidth", "="), ("Metadata", "M"), ("DefineWord", "d"),
        ("TableOfContents", "t"), ("Follow", "f"), ("OpenImage", "o"), ("RegexSearch", "/"),
        ("ShowHideProgress", "s"), ("MarkPosition", "m"), ("JumpToPosition", "`"), ("AddBookmark", "b"),
        ("ShowBookmarks", "B"), ("Quit", "q"), ("Help", "?"), ("SwitchColor", "c"), ("TTSToggle", "!"),
        ("DoubleSpreadToggle", "D"), ("ResetTotal", "r"), ("ResetProgress", "R"),
    ];

    static readonly Dictionary<string, string[]> Builtin = new()
    {
        ["ScrollUp"] = ["<Up>"],
        ["ScrollDown"] = ["<Down>"],
        ["PageUp"] = ["<PgUp>", "<Left>"],
        ["PageDown"] = ["<PgDn>", " ", "<Right>"],
        ["BeginningOfCh"] = ["<Home>"],
        ["EndOfCh"] = ["<End>"],
        ["TableOfContents"] = ["<Tab>"],
        ["Follow"] = ["<Enter>"],
        ["Quit"] = ["<C-c>", "<Esc>"],
        ["Help"] = ["<F1>"],
    };

    readonly Dictionary<string, HashSet<string>> _keys = new();
    /// <summary>The user-visible binding per action (for the help window).</summary>
    public readonly List<(string Action, string Keys)> UserKeys = new();

    public Keymap(Dictionary<string, string> user)
    {
        foreach (var (action, def) in Defaults)
        {
            var spec = user.TryGetValue(action, out var u) && !string.IsNullOrEmpty(u) ? u : def;
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var k in Split(spec)) set.Add(k);
            if (Builtin.TryGetValue(action, out var b)) foreach (var k in b) set.Add(k);
            _keys[action] = set;
            UserKeys.Add((action, spec));
        }
    }

    /// <summary>"k", "<C-d>", or several separated by spaces ("j <C-n>").</summary>
    internal static IEnumerable<string> Split(string spec)
    {
        if (spec.Length == 1) { yield return spec; yield break; }
        foreach (var part in spec.Split(' ', StringSplitOptions.RemoveEmptyEntries)) yield return part;
    }

    public bool Is(string action, Tui.Key key) => _keys.TryGetValue(action, out var s) && s.Contains(key.Name);
    public string First(string action) => _keys[action].First();
}

/// <summary>Library key bindings: the user's keys are translated to the default ones, which the library handles.</summary>
public sealed class LibraryKeymap
{
    public static readonly (string Action, string Default)[] Defaults =
    [
        ("Down", "j"), ("Up", "k"), ("Top", "g"), ("Bottom", "G"), ("Open", "l"),
        ("Search", "/"), ("NextMatch", "n"), ("PrevMatch", "N"), ("Filter", "f"), ("Sort", "s"), ("ReverseSort", "S"),
        ("Details", "i"), ("Covers", "c"), ("Tracker", "t"),
        ("ToggleFinished", "m"), ("MarkUnread", "U"), ("ResetTotal", "r"), ("ResetProgress", "R"), ("Remove", "d"), ("Undo", "u"), ("Delete", "D"),
        ("AddFolder", "a"), ("Rescan", "<C-r>"), ("Command", ":"), ("Help", "?"), ("Quit", "q"),
    ];

    readonly Dictionary<string, string> _map = new();
    /// <summary>Bindings that differ from the defaults (for the help window).</summary>
    public readonly List<(string Action, string Keys)> Changed = new();

    public LibraryKeymap(Dictionary<string, string> user)
    {
        foreach (var (action, def) in Defaults)
            if (user.TryGetValue(action, out var spec) && !string.IsNullOrEmpty(spec) && spec != def)
            {
                Changed.Add((action, spec));
                _map[def] = ""; // the old key is free now
            }
        foreach (var (action, spec) in Changed)
            foreach (var key in Keymap.Split(spec)) _map[key] = Defaults.First(d => d.Action == action).Default;
    }

    /// <summary>The default key for what the user pressed; "" when it does nothing any more.</summary>
    public string Translate(string key) => _map.GetValueOrDefault(key, key);
}

/// <summary>
/// folio's settings, one file per topic: config.json (general), reader.json (reader), theme.json (colours),
/// keys.json (key bindings), tracker.json (goals and time tracking).
/// </summary>
public sealed class Config
{
    public static readonly string[] Files = ["config.json", "reader.json", "theme.json", "keys.json", "tracker.json"];

    public Settings Setting { get; private set; } = new();
    public ReaderSettings Reader { get; private set; } = new();
    public ThemeConfig Theme { get; private set; } = new();
    public KeysConfig KeyBindings { get; private set; } = new();
    public TrackerConfig Tracker { get; private set; } = new();

    Keymap? _keymap;
    public Keymap Keys => _keymap ??= new Keymap(KeyBindings.Reader);

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // "<C-d>", not "\u003CC-d\u003E"
        Converters = { new JsonStringEnumConverter() },
    };

    /// <exception cref="InvalidDataException">A file is not valid; the message names it.</exception>
    public static Config Load(string? root = null)
    {
        root ??= AppPaths.Root;
        string main = Path.Combine(root, Files[0]), reader = Path.Combine(root, Files[1]);
        var cfg = new Config();
        bool old = false;
        if (!File.Exists(main)) cfg.TakeEpy();
        else if (Parse(main, t => JsonNode.Parse(t) as JsonObject) is { } o)
        {
            if ((o["Setting"] ?? o["Keymap"]) is JsonObject)
            {
                // the first versions had everything in config.json
                Parse(main, _ => { cfg.TakeSingleFile(o); return true; });
                old = true;
                TryIo(() => File.Copy(main, Path.Combine(root, "config.old.json"), overwrite: true));
            }
            // versions before reader.json had the reader's settings in config.json
            else if (!File.Exists(reader)) Parse(main, _ => { cfg.Reader = Merge(cfg.Reader, o); return true; });
        }

        cfg.Reader = Sync(reader, cfg.Reader); // before config.json, which drops the settings that moved here
        cfg.Setting = Sync(main, cfg.Setting, read: !old);
        cfg.Theme = Sync(Path.Combine(root, Files[2]), cfg.Theme, fix: t =>
        {
            t.Library ??= new();
            t.Reader?.RemoveAll(x => x == null);
            if (t.Reader is not { Count: > 0 }) t.Reader = ThemeConfig.BuiltIn();
        });
        cfg.KeyBindings = Sync(Path.Combine(root, Files[3]), cfg.KeyBindings, fix: k => k.Complete());
        cfg.Tracker = Sync(Path.Combine(root, Files[4]), cfg.Tracker);
        return cfg;
    }

    /// <summary>Read a file over the defaults, then write it back if settings are missing in it.</summary>
    static T Sync<T>(string path, T value, bool read = true, Action<T>? fix = null) where T : class
    {
        string? text = null;
        if (read && File.Exists(path)) value = Parse(path, t => JsonSerializer.Deserialize<T>(text = t, Json)) ?? value;
        fix?.Invoke(value);
        var full = JsonSerializer.Serialize(value, Json);
        if (full != text) TryIo(() => File.WriteAllText(path, full));
        return value;
    }

    static T Parse<T>(string path, Func<string, T> parse)
    {
        try { return parse(File.ReadAllText(path)); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new InvalidDataException($"{path}: {e.Message}"); }
    }

    static void TryIo(Action a)
    {
        try { a(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // read-only home: run with what we have
    }

    /// <summary>Start from epy's configuration.json so its settings and keys carry over.</summary>
    void TakeEpy()
    {
        if (AppPaths.EpyDir is not { } dir) return;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "configuration.json"))) is JsonObject o) TakeSingleFile(o);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException) { }
    }

    /// <summary>The layout of epy's configuration.json and of older folio versions: "Setting" and "Keymap".</summary>
    void TakeSingleFile(JsonObject o)
    {
        if (o["Setting"] is JsonObject s)
        {
            Setting = Merge(Setting, s);
            Reader = Merge(Reader, s);
            Tracker = Merge(Tracker, s);
            int Int(string key, int fallback) => s[key] is JsonValue v && v.TryGetValue(out int n) && n is >= -1 and <= 255 ? n : fallback;
            foreach (var (theme, name) in Theme.Reader.Zip(["Default", "Dark", "Light"]))
            {
                theme.Foreground = new(Int(name + "ColorFG", theme.Foreground.Value));
                theme.Background = new(Int(name + "ColorBG", theme.Background.Value));
            }
            Theme.Start = Theme.Reader[Math.Clamp(Int("ColorTheme", 0), 0, 2)].Name;
        }
        if (o["Keymap"] is JsonObject km)
            foreach (var (k, v) in km)
                if (v?.GetValueKind() == JsonValueKind.String) KeyBindings.Reader[k] = v.GetValue<string>();
    }

    static T Merge<T>(T value, JsonObject from)
    {
        var merged = JsonSerializer.SerializeToNode(value, Json)!.AsObject();
        foreach (var (k, v) in from)
            if (merged.ContainsKey(k) && v != null) merged[k] = v.DeepClone();
        return merged.Deserialize<T>(Json)!;
    }
}
