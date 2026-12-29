using System.Text.RegularExpressions;
using Folio.Tui;

namespace Folio.Data;

/// <summary>
/// Key bindings of one part of folio: action → keys, separated by spaces ("j &lt;Down&gt;").
/// A key is a character, a name ("&lt;C-d&gt;") or several of them pressed one after another ("gg").
/// </summary>
public sealed class Keymap
{
    // For Upgrade, the first key is the one that older keys.json files list; the others were fixed in the code.
    public static readonly (string Action, string Default)[] Reader =
    [
        ("ScrollUp", "k <Up>"), ("ScrollDown", "j <Down>"), ("PageUp", "h <PgUp> <Left>"), ("PageDown", "l <PgDn> <Space> <Right>"),
        ("HalfScreenUp", "<C-u>"), ("HalfScreenDown", "<C-d>"),
        ("NextChapter", "L"), ("PrevChapter", "H"), ("BeginningOfCh", "g <Home>"), ("EndOfCh", "G <End>"),
        ("Shrink", "-"), ("Enlarge", "+"), ("SetWidth", "="), ("Metadata", "M"), ("DefineWord", "d"),
        ("TableOfContents", "t <Tab>"), ("Follow", "f <Enter>"), ("OpenImage", "o"),
        ("RegexSearch", "/"), ("NextMatch", "n"), ("PrevMatch", "N"),
        ("ShowHideProgress", "s"), ("MarkPosition", "m"), ("JumpToPosition", "`"), ("AddBookmark", "b"),
        ("ShowBookmarks", "B"), ("Quit", "q <Esc> <C-c>"), ("Help", "? <F1>"), ("SwitchColor", "c"), ("TTSToggle", "!"),
        ("DoubleSpreadToggle", "D"), ("ResetTotal", "r"), ("ResetProgress", "R"), ("Redraw", "<C-l>"),
        ("BoldWordStarts", "w"), ("FocusMode", "F"),
    ];

    public static readonly (string Action, string Default)[] Library =
    [
        ("Down", "j <Down> <C-n> <C-e>"), ("Up", "k <Up> <C-p> <C-y>"), ("Top", "gg <Home>"), ("Bottom", "G <End>"),
        ("HalfPageDown", "<C-d>"), ("HalfPageUp", "<C-u>"), ("PageDown", "<C-f> <PgDn> <Space>"), ("PageUp", "<C-b> <PgUp>"),
        ("ScreenTop", "H"), ("ScreenMiddle", "M"), ("ScreenBottom", "L"), ("Open", "l o <Enter> <Right>"),
        ("Search", "/"), ("NextMatch", "n"), ("PrevMatch", "N"), ("ClearSearch", "<Esc>"),
        ("Filter", "f <Tab>"), ("PrevFilter", "<S-Tab>"), ("Sort", "s"), ("ReverseSort", "S"),
        ("Details", "i"), ("Covers", "c"), ("Tracker", "t"), ("Settings", ","),
        ("ToggleFinished", "m"), ("MarkUnread", "U"), ("ResetTotal", "r"), ("ResetProgress", "R"), ("Remove", "dd"), ("Undo", "u"), ("Delete", "D"), ("EditTags", "T"),
        ("AddFolder", "a"), ("Catalog", "O"), ("Rescan", "<C-r>"), ("Command", ":"), ("Help", "? <F1>"), ("Redraw", "<C-l>"), ("Quit", "q ZZ ZQ <C-c>"),
    ];

    /// <summary>Lists and questions; they scroll with the keys of the reader or the library.</summary>
    public static readonly (string Action, string Default)[] Windows =
        [("Delete", "d"), ("DeleteNow", "D"), ("Yes", "y Y"), ("No", "n N")];

    /// <summary>The line where you type a search or a name.</summary>
    public static readonly (string Action, string Default)[] Prompt =
        [("Accept", "<Enter>"), ("DeleteChar", "<BS>"), ("DeleteWord", "<C-w>"), ("DeleteAll", "<C-u>"), ("Cancel", "<Esc> <C-c>")];

    /// <summary>Without a key for these the user could not leave; they fall back to their last default key.</summary>
    static readonly string[] Required = ["Quit", "Accept", "Cancel"];

    /// <summary>The action of a user's command is this and its keys, as in keys.json.</summary>
    public const string Command = "$";
    const string DoPrefix = "action:";
    const char Then = '\t'; // between the keys of a sequence

    static readonly Dictionary<string, string> Names = new[]
        { "Up", "Down", "Left", "Right", "PgUp", "PgDn", "Home", "End", "Del", "Ins", "Esc", "Enter", "BS", "Tab", "S-Tab" }
        .Concat(Enumerable.Range(1, 12).Select(i => $"F{i}"))
        .Concat(Enumerable.Range('a', 26).Select(c => $"C-{(char)c}"))
        .Select(n => $"<{n}>").Append("<Space>")
        .ToDictionary(n => n, n => n == "<Space>" ? " " : n, StringComparer.OrdinalIgnoreCase);

    readonly Dictionary<string, string> _actions = new(); // keys → action
    string _pending = "";

    public Keymap((string Action, string Default)[] defaults, Dictionary<string, string> user)
    {
        var all = defaults.Select(d => (d.Action, Keys: Ids(user.GetValueOrDefault(d.Action, d.Default)), Default: Ids(d.Default))).ToList();
        // a key that the user chose wins over the same key in a default binding
        foreach (var (action, keys, _) in all.OrderBy(a => a.Keys.ToHashSet().SetEquals(a.Default)))
            foreach (var id in keys)
                if (!_actions.Keys.Any(o => o == id || o.StartsWith(id + Then) || id.StartsWith(o + Then))) _actions[id] = action;
        foreach (var (action, _, def) in all)
            if (Required.Contains(action) && !_actions.ContainsValue(action)) _actions[def[^1]] = action;
    }

    /// <summary>The first keys of an unfinished sequence, for display.</summary>
    public string Pending => Show(_pending);

    /// <summary>
    /// Collect sequences: returns <see cref="Key.None"/> while one is unfinished (or was wrong), the whole sequence as one key
    /// at its end, and any other key unchanged.
    /// </summary>
    public Key Feed(Key k)
    {
        if (k == Key.Resize || k == Key.Wake || k == Key.None) return k;
        var id = _pending.Length == 0 ? k.Name : _pending + Then + k.Name;
        bool first = _pending.Length == 0;
        _pending = "";
        if (_actions.ContainsKey(id)) return first ? k : new Key(id);
        if (_actions.Keys.Any(o => o.StartsWith(id + Then))) { _pending = id; return Key.None; }
        return first ? k : Key.None;
    }

    public string? ActionOf(Key k) => k.Name.StartsWith(DoPrefix) ? k.Name[DoPrefix.Length..] : _actions.GetValueOrDefault(k.Name);
    public bool Is(string action, Key k) => ActionOf(k) == action;

    /// <summary>A key that runs an action, whatever its binding is.</summary>
    public static Key Do(string action) => new(DoPrefix + action);

    /// <summary>All keys of an action, for display.</summary>
    public string KeysOf(string action) => string.Join(' ', _actions.Where(a => a.Value == action).Select(a => Show(a.Key)));
    public string First(string action) => KeysOf(action).Split(' ')[0];

    static string Show(string id) => string.Concat(id.Split(Then).Select(k => k == " " ? "<Space>" : k));

    static string[] Split(string? spec) =>
        spec == " " ? ["<Space>"] : (spec ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    static List<string> Ids(string? spec) => Split(spec).Select(Parse).OfType<string>().Distinct().ToList();

    static readonly Regex KeyPattern = new("<[^<>]+>|.");

    /// <summary>"gg" → "g\tg"; null when it is not a key. Digits are counts, so nothing starts with one.</summary>
    static string? Parse(string token)
    {
        var parts = KeyPattern.Matches(token).Select(m => m.Value).ToList();
        if (char.IsAsciiDigit(token[0]) || parts.Count > 1 && parts.Contains("<")) return null; // "<C-d" without the end
        var keys = parts.Select(p => p.Length == 1 ? p : Names.GetValueOrDefault(p)).ToList();
        return keys.Contains(null) ? null : string.Join(Then, keys);
    }

    /// <summary>Add the missing actions and check the others.</summary>
    /// <exception cref="InvalidDataException">Something in the list is not a key.</exception>
    internal static void Complete(string section, Dictionary<string, string> user, (string Action, string Default)[] defaults, bool sequences = true)
    {
        foreach (var (action, def) in defaults)
            if (!user.TryAdd(action, def))
                foreach (var token in Split(user[action]))
                    if (Parse(token) is not { } id || !sequences && id.Contains(Then))
                        throw new InvalidDataException($"{section}.{action}: \"{token}\" is not a key{(sequences ? "" : " (only single keys work here)")}");
    }

    /// <summary>A file from before all keys were listed: add the keys that were fixed in the code.</summary>
    internal static void Upgrade(Dictionary<string, string> user, (string Action, string Default)[] defaults)
    {
        var used = user.Values.SelectMany(Ids).ToHashSet();
        foreach (var (action, def) in defaults)
        {
            if (!user.TryGetValue(action, out var spec)) continue;
            var keys = Split(spec).Where(t => Parse(t) != null).ToList();
            // these were one key in the file, pressed twice
            if (action is "Top" or "Remove") keys = keys.Select(k => k.Length == 1 ? k + k : k).ToList();
            var all = Split(def);
            user[action] = keys.Count == 0 || keys.SequenceEqual([all[0]]) ? def
                : string.Join(' ', keys.Concat(all.Skip(1).Where(t => !used.Contains(Parse(t)!))).Distinct());
        }
    }
}
