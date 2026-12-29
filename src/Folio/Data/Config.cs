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
    /// <summary>Books from a catalog.</summary>
    public static string Books => Path.Combine(Root, "books");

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

    /// <summary>The start of each word is bold.</summary>
    public bool BoldWordStarts { get; set; } = false;
    /// <summary>All paragraphs are dim except the current one.</summary>
    public bool FocusMode { get; set; } = false;

    // ---- pages
    public bool StartWithDoubleSpread { get; set; } = false;
    /// <summary>Empty columns at the left and right edge in the two-column view, and between the columns.</summary>
    public int SpreadMargin { get; set; } = 10;
    public int SpreadGap { get; set; } = 7;
    /// <summary>Draw images inside the text; off shows only [IMAGE].</summary>
    public bool ImagesInText { get; set; } = true;
    /// <summary>Scroll through the whole book as one text; off stops at the end of each chapter.</summary>
    public bool SeamlessBetweenChapters { get; set; } = true;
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
    /// <summary>File type → a command that prints the file as HTML or text: "odt": "pandoc -t html {file}".</summary>
    public Dictionary<string, string>? Converters { get; set; } // null = a file from before HTML could be opened
    /// <summary>Book covers in the details panel.</summary>
    public bool Covers { get; set; } = true;
    public int CoverHeight { get; set; } = 16;

    /// <summary>A folder that a program such as OneDrive or Syncthing copies to your other computers. Empty: no sync.</summary>
    public string SyncFolder { get; set; } = "";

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
            if (int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n) && n is >= -1 and <= 255) return new(n);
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
    /// <summary>The selected row of a list and the current search result; both "default" = reversed colours.</summary>
    public ThemeColor SelectionForeground { get; set; } = ThemeColor.Default;
    public ThemeColor SelectionBackground { get; set; } = ThemeColor.Default;
    /// <summary>Messages and prompts in the bottom row; both "default" = reversed colours.</summary>
    public ThemeColor StatusForeground { get; set; } = ThemeColor.Default;
    public ThemeColor StatusBackground { get; set; } = ThemeColor.Default;

    ThemeColor? _code, _codeBack, _comment, _string, _keyword;
    /// <summary>Background of code. When it is not set: the theme's background, a little lighter or darker.</summary>
    public ThemeColor CodeBackground
    {
        get
        {
            if (_codeBack is { } set) return set;
            // the terminal's own background is not known: dark, and CodeForeground makes the text fit
            var (r, g, b) = Tui.Style.ToRgb(Background.Value < 0 ? 235 : Background.Value);
            int to = Tui.Style.IsLight(Background.Value) ? 0 : 255;
            return new(Tui.Style.Rgb(r + (to - r) / 10, g + (to - g) / 10, b + (to - b) / 10));
        }
        set => _codeBack = value;
    }
    /// <summary>The terminal's own text colour may be unreadable on <see cref="CodeBackground"/>, so choose one that is not.</summary>
    public ThemeColor CodeForeground
    {
        get => _code ?? (Foreground.Value >= 0 || CodeBackground.Value < 0 ? Foreground : OnCode(238, 252));
        set => _code = value;
    }
    public ThemeColor CodeComment { get => _comment ?? OnCode(241, 246); set => _comment = value; }
    public ThemeColor CodeString { get => _string ?? OnCode(22, 114); set => _string = value; }
    public ThemeColor CodeKeyword { get => _keyword ?? OnCode(90, 176); set => _keyword = value; }

    ThemeColor OnCode(int light, int dark) =>
        new(Tui.Style.IsLight(CodeBackground.Value < 0 ? Background.Value : CodeBackground.Value) ? light : dark);

    internal Tui.Style Selection => ThemeConfig.Highlight(SelectionForeground, SelectionBackground);
    internal Tui.Style Status => ThemeConfig.Highlight(StatusForeground, StatusBackground);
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
    /// <summary>The selected book; both "default" = reversed colours.</summary>
    public ThemeColor SelectionForeground { get; set; } = ThemeColor.Default;
    public ThemeColor SelectionBackground { get; set; } = ThemeColor.Default;

    internal Tui.Style Selection => ThemeConfig.Highlight(SelectionForeground, SelectionBackground);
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

    internal static Tui.Style Highlight(ThemeColor fg, ThemeColor bg) =>
        fg.Value < 0 && bg.Value < 0 ? new(Attr: Tui.Attr.Reverse) : new(fg.Value, bg.Value);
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

/// <summary>keys.json: every key of the app. An empty text switches an action off.</summary>
public sealed class KeysConfig
{
    public Dictionary<string, string> Reader { get; set; } = new();
    public Dictionary<string, string> Library { get; set; } = new();
    public Dictionary<string, string> Windows { get; set; } = new();
    public Dictionary<string, string> Prompt { get; set; } = new();
    /// <summary>The user's own commands in the reader: keys → command line.</summary>
    public Dictionary<string, string> Commands { get; set; } = new();

    /// <summary>List every action, so that the file shows what can be changed.</summary>
    internal void Complete()
    {
        Reader ??= new();
        Library ??= new();
        Windows ??= new();
        Prompt ??= new();
        Commands ??= new();
        Keymap.Complete("Commands", Commands.Keys.ToDictionary(k => k), [.. Commands.Keys.Select(k => (k, ""))]);
        // files from before ResetTotal have the old default keys, which now reset the progress
        Reader.Remove("Library"); // same as Quit
        if (!Library.ContainsKey("ResetTotal") && Library.GetValueOrDefault("Rescan") == "r") Library.Remove("Rescan");
        if (!Reader.ContainsKey("NextMatch")) Keymap.Upgrade(Reader, Keymap.Reader);
        if (!Library.ContainsKey("ClearSearch")) Keymap.Upgrade(Library, Keymap.Library);
        Keymap.Complete("Reader", Reader, Keymap.Reader);
        Keymap.Complete("Library", Library, Keymap.Library);
        Keymap.Complete("Windows", Windows, Keymap.Windows, sequences: false);
        Keymap.Complete("Prompt", Prompt, Keymap.Prompt, sequences: false);
    }
}

/// <summary>
/// folio's settings, one file per topic: config.json (general), reader.json (reader), theme.json (colours),
/// keys.json (key bindings), tracker.json (goals and time tracking).
/// </summary>
public sealed class Config
{
    public const string MainFile = "config.json", ReaderFile = "reader.json", ThemeFile = "theme.json", KeysFile = "keys.json", TrackerFile = "tracker.json";
    public static readonly string[] Files = [MainFile, ReaderFile, ThemeFile, KeysFile, TrackerFile];
    string _root = "";

    public Settings Setting { get; private set; } = new();
    public ReaderSettings Reader { get; private set; } = new();
    public ThemeConfig Theme { get; private set; } = new();
    public KeysConfig KeyBindings { get; private set; } = new();
    public TrackerConfig Tracker { get; private set; } = new();

    /// <summary>The commands come first, so their keys win over all others.</summary>
    public Keymap ReaderKeys
    {
        get
        {
            var commands = KeyBindings.Commands.Where(c => !string.IsNullOrWhiteSpace(c.Value)).Select(c => c.Key).ToList();
            var user = new Dictionary<string, string>(KeyBindings.Reader);
            foreach (var keys in commands) user[Keymap.Command + keys] = keys;
            return new([.. commands.Select(keys => (Keymap.Command + keys, "")), .. Keymap.Reader], user);
        }
    }
    public Keymap LibraryKeys => new(Keymap.Library, KeyBindings.Library);
    public Keymap WindowKeys => new(Keymap.Windows, KeyBindings.Windows);
    public Keymap PromptKeys => new(Keymap.Prompt, KeyBindings.Prompt);

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString, // the settings page sends what the user typed
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // "<C-d>", not "\u003CC-d\u003E"
        Converters = { new JsonStringEnumConverter() },
    };

    /// <exception cref="InvalidDataException">A file is not valid; the message names it.</exception>
    public static Config Load(string? root = null)
    {
        root ??= AppPaths.Root;
        string main = Path.Combine(root, Files[0]), reader = Path.Combine(root, Files[1]);
        var cfg = new Config { _root = root };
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
        cfg.Setting = Sync(main, cfg.Setting, read: !old, fix: s =>
        {
            if (s.Converters != null) return;
            s.Converters = new();
            s.ScanIgnore = [.. (s.ScanIgnore ?? []).Union(["html", "htm"])]; // saved web pages must not fill the library
        });
        cfg.Theme = Sync(Path.Combine(root, Files[2]), cfg.Theme, fix: t =>
        {
            t.Library ??= new();
            t.Reader?.RemoveAll(x => x == null);
            if (t.Reader is not { Count: > 0 }) t.Reader = ThemeConfig.BuiltIn();
        });
        var keys = Path.Combine(root, Files[3]);
        cfg.KeyBindings = Sync(keys, cfg.KeyBindings, fix: k =>
        {
            try { k.Complete(); }
            catch (InvalidDataException e) { throw new InvalidDataException($"{keys}: {e.Message}"); }
        });
        cfg.Tracker = Sync(Path.Combine(root, Files[4]), cfg.Tracker);
        return cfg;
    }

    /// <summary>
    /// Write one choice that the user made in the app. Only this value changes:
    /// the user may have edited the file since the start. A file with an error stays as it is.
    /// </summary>
    public void Remember(string file, string name, JsonNode value) => TryIo(() =>
    {
        var path = Path.Combine(_root, file);
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true }) is not JsonObject o) return;
            o[name] = value;
            File.WriteAllText(path, o.ToJsonString(Json));
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { }
    });

    /// <summary>Read the files again: the user may have edited them since the start.</summary>
    /// <exception cref="InvalidDataException">A file is not valid; the settings stay as they were.</exception>
    public void Reload()
    {
        var c = Load(_root);
        (Setting, Reader, Theme, KeyBindings, Tracker) = (c.Setting, c.Reader, c.Theme, c.KeyBindings, c.Tracker);
    }

    public string PathOf(string file) => Path.Combine(_root, file);

    object Section(string file) => file switch
    {
        MainFile => Setting,
        ReaderFile => Reader,
        ThemeFile => Theme,
        KeysFile => KeyBindings,
        TrackerFile => Tracker,
        _ => throw new ArgumentException(file),
    };

    /// <summary>All settings of one file, as they are in it.</summary>
    public JsonObject Contents(string file) => JsonSerializer.SerializeToNode(Section(file), Section(file).GetType(), Json)!.AsObject();

    /// <summary>Change one value in a file and use it. <paramref name="path"/> has the names (or list positions) that lead to it; null removes it.</summary>
    /// <exception cref="InvalidDataException">The value does not fit, or a file has an error. The file stays as it is.</exception>
    public void Change(string file, string[] path, JsonNode? value)
    {
        Reload();
        var root = Contents(file);
        JsonNode? at = root;
        foreach (var name in path[..^1])
            at = at switch
            {
                JsonObject o => o[name],
                JsonArray a when int.TryParse(name, out int i) && i < a.Count => a[i],
                _ => null,
            };
        if (at is not JsonObject parent) throw new InvalidDataException($"{file} has changed, try again");
        if (value == null) parent.Remove(path[^1]);
        else parent[path[^1]] = value;

        var text = root.ToJsonString(Json);
        try { (JsonSerializer.Deserialize(text, Section(file).GetType(), Json) as KeysConfig)?.Complete(); }
        catch (JsonException e)
        {
            // the messages of .NET name its types; ours explain the value
            throw new InvalidDataException(e.Message.Contains(" Path: ") ? $"{path[^1]} cannot be {value?.ToJsonString(Json)}" : $"{path[^1]}: {e.Message}");
        }
        File.WriteAllText(PathOf(file), text);
        Reload();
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
