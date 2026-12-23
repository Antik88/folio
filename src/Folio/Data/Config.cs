using System.Text.Json;
using System.Text.Json.Nodes;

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
    public static string ConfigFile => Path.Combine(Root, "config.json");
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

public sealed class Settings
{
    // ---- epy's settings (same names and meaning)
    public string DefaultViewer { get; set; } = "auto";
    public string DictionaryClient { get; set; } = "auto";
    public bool ShowProgressIndicator { get; set; } = true;
    public bool PageScrollAnimation { get; set; } = false;
    public bool MouseSupport { get; set; } = false;
    public bool StartWithDoubleSpread { get; set; } = false;
    public int DefaultColorFG { get; set; } = -1;
    public int DefaultColorBG { get; set; } = -1;
    public int DarkColorFG { get; set; } = 252;
    public int DarkColorBG { get; set; } = 235;
    public int LightColorFG { get; set; } = 238;
    public int LightColorBG { get; set; } = 253;
    public bool SeamlessBetweenChapters { get; set; } = false;
    public string? PreferredTTSEngine { get; set; }
    public List<string> TTSEngineArgs { get; set; } = new();

    // ---- folio's own
    /// <summary>Default text width for books opened for the first time.</summary>
    public int DefaultTextWidth { get; set; } = 80;
    /// <summary>Colour theme to start with: 0 default, 1 dark, 2 light (c cycles them).</summary>
    public int ColorTheme { get; set; } = 0;
    /// <summary>Book covers in the library's details panel.</summary>
    public bool Covers { get; set; } = true;
    /// <summary>Use the 256-colour palette instead of 24-bit colour.</summary>
    public bool Colors256 { get; set; } = false;
    /// <summary>A pause longer than this (no key pressed) does not count as reading time.</summary>
    public int IdleMinutes { get; set; } = 10;
    /// <summary>Progress from which a book counts as finished.</summary>
    public double FinishedThreshold { get; set; } = 0.99;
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
        ("DoubleSpreadToggle", "D"), ("Library", "R"),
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
    static IEnumerable<string> Split(string spec)
    {
        if (spec.Length == 1) { yield return spec; yield break; }
        foreach (var part in spec.Split(' ', StringSplitOptions.RemoveEmptyEntries)) yield return part;
    }

    public bool Is(string action, Tui.Key key) => _keys.TryGetValue(action, out var s) && s.Contains(key.Name);
    public string First(string action) => _keys[action].First();
}

public sealed class Config
{
    public Settings Setting { get; set; } = new();
    public Dictionary<string, string> Keymap { get; set; } = new();

    Keymap? _keymap;
    public Keymap Keys => _keymap ??= new Keymap(Keymap);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static Config Load()
    {
        var path = AppPaths.ConfigFile;
        Config cfg;
        if (File.Exists(path))
        {
            try
            {
                cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(path), Json) ?? new Config();
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"{path}: {e.Message}");
            }
            // add settings introduced by newer versions, keep the user's values
            Save(cfg);
        }
        else
        {
            cfg = FromEpy() ?? new Config();
            Save(cfg);
        }
        foreach (var (action, def) in Data.Keymap.Defaults) cfg.Keymap.TryAdd(action, def);
        return cfg;
    }

    static void Save(Config cfg)
    {
        foreach (var (action, def) in Data.Keymap.Defaults) cfg.Keymap.TryAdd(action, def);
        try { File.WriteAllText(AppPaths.ConfigFile, JsonSerializer.Serialize(cfg, Json)); }
        catch (IOException) { }
    }

    /// <summary>Start from epy's configuration.json so its settings and keys carry over.</summary>
    static Config? FromEpy()
    {
        var dir = AppPaths.EpyDir;
        if (dir == null) return null;
        var file = Path.Combine(dir, "configuration.json");
        if (!File.Exists(file)) return null;
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(file));
            var cfg = new Config();
            if (node?["Setting"] is JsonObject s)
            {
                var merged = JsonSerializer.SerializeToNode(cfg.Setting, Json)!.AsObject();
                foreach (var (k, v) in s)
                    if (merged.ContainsKey(k) && v != null) merged[k] = v.DeepClone();
                cfg.Setting = merged.Deserialize<Settings>(Json) ?? new Settings();
                // epy turns animation off on Windows anyway
                cfg.Setting.PageScrollAnimation = false;
            }
            if (node?["Keymap"] is JsonObject km)
                foreach (var (k, v) in km)
                    if (v?.GetValueKind() == JsonValueKind.String) cfg.Keymap[k] = v.GetValue<string>();
            return cfg;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
