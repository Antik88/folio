using System.Text.Json;
using System.Text.Json.Nodes;
using Folio.Data;
using Folio.Text;
using Folio.Tui;

namespace Folio.Browser;

/// <summary>The settings page: every value of the settings files, to see and to change.</summary>
public sealed class SettingsView(Terminal term, Screen scr, Config cfg)
{
    /// <summary>A value in a file. Without a path: the title of the file. With <paramref name="Add"/>: the place for a new entry.</summary>
    public sealed record Row(string File, string[] Path, string Label, JsonNode? Value, bool Add = false);

    List<Row> _rows = Rows(cfg);
    Keymap _keys = cfg.LibraryKeys;
    int _cursor, _top;
    string _query = "", _message = "";

    Row Current => _rows[_cursor];
    int ListRows => Math.Max(1, scr.Rows - 2);

    public static List<Row> Rows(Config cfg)
    {
        var rows = new List<Row>();
        foreach (var file in Config.Files)
        {
            rows.Add(new(file, [], file, null));
            Walk(file, cfg.Contents(file), [], "");
        }
        return rows;

        void Walk(string file, JsonObject o, string[] path, string label)
        {
            foreach (var (name, value) in o)
            {
                string[] p = [.. path, name];
                if (value is JsonObject child)
                {
                    Walk(file, child, p, $"{label}{name}.");
                    if (IsOwnList(p)) rows.Add(new(file, p, $"{label}{name}.", null, Add: true));
                }
                else if (value is JsonArray list && list.Any(x => x is JsonObject))
                    for (int i = 0; i < list.Count; i++) Walk(file, list[i]!.AsObject(), [.. p, $"{i}"], $"{label}{name}.{list[i]!["Name"]}.");
                else rows.Add(new(file, p, label + name, value));
            }
        }
    }

    /// <summary>The user makes the entries of these; the others have a fixed set of names.</summary>
    static bool IsOwnList(string[] path) => path is [nameof(Settings.Converters)] or [nameof(KeysConfig.Commands)];

    /// <summary>The values to choose from, or null when the user types the value.</summary>
    public static string[]? Choices(Row row, Config cfg) => row switch
    {
        { Value: JsonValue v } when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => ["true", "false"],
        { File: Config.MainFile, Path: [nameof(Settings.LibraryFilter)] } => LibraryView.Filters,
        { File: Config.MainFile, Path: [nameof(Settings.LibrarySort)] } => LibraryView.Sorts,
        { File: Config.ReaderFile, Path: [nameof(ReaderSettings.HeadingAlign)] } => Enum.GetNames<HeadingAlign>(),
        { File: Config.ThemeFile, Path: [nameof(ThemeConfig.Start)] } => [.. cfg.Theme.Reader.Select(t => t.Name)],
        { File: Config.TrackerFile, Path: [nameof(TrackerConfig.WeekStart)] } => Enum.GetNames<DayOfWeek>(),
        _ => null,
    };

    /// <summary>A value as the user sees and types it: a list has commas, or is JSON when its items have commas themselves.</summary>
    public static string Show(JsonNode? value)
    {
        if (value is not JsonArray list) return value?.ToString() ?? "";
        var items = list.Select(x => x?.ToString() ?? "").ToList();
        return items.Any(x => x.Contains(',') || x != x.Trim() || x.Length == 0) || items is [['[', ..], ..] ? list.ToJsonString() : string.Join(", ", items);
    }

    /// <summary>What the user typed, as the new value of a row; null removes the entry.</summary>
    /// <exception cref="JsonException">A list that starts like JSON but is not.</exception>
    public static JsonNode? Parse(Row row, string text)
    {
        if (row.Value is JsonArray)
            return text.TrimStart().StartsWith('[')
                ? JsonNode.Parse(text)
                : new JsonArray([.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => JsonValue.Create(x))]);
        if (row.Value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return JsonValue.Create(text == "true");
        return text.Trim().Length == 0 && IsOwnList(row.Path[..^1]) ? null : JsonValue.Create(text);
    }

    // --------------------------------------------------------------- drawing
    void Draw()
    {
        var theme = cfg.Theme.Library;
        Style muted = new(theme.Muted.Value), accent = new(theme.Accent.Value);
        scr.Resize();
        scr.Base = new Style(theme.Foreground.Value, theme.Background.Value);
        scr.Clear();
        int cols = scr.Cols;
        _cursor = Math.Clamp(_cursor, 0, _rows.Count - 1);
        _top = Math.Clamp(_top, Math.Max(0, _cursor - ListRows + 1), _cursor);

        scr.Put(0, 0, TextWidth.Fit(" Settings", cols), new Style(theme.HeaderForeground.Value, theme.HeaderBackground.Value, Attr.Bold));
        int width = Math.Min(_rows.Max(r => TextWidth.Of(r.Label)) + 2, cols / 2);
        for (int i = 0; i < ListRows && _top + i < _rows.Count; i++)
        {
            var row = _rows[_top + i];
            bool title = row.Path.Length == 0;
            string value = title ? "" : row.Add ? "(add)" : Show(row.Value) is { Length: > 0 } s ? s : "\"\"";
            string text = title ? " " + row.Label : "   " + TextWidth.Fit(row.Label, width) + value;
            var style = title ? accent.With(Attr.Bold) : row.Add ? muted : default;
            if (_top + i == _cursor) scr.Put(1 + i, 0, TextWidth.Fit(text, cols), style.Over(theme.Selection));
            else scr.Put(1 + i, 0, TextWidth.Fit(text, cols, pad: false), style);
        }

        string K(string action) => _keys.First(action);
        string hint = Current.Path.Length == 0 ? AppPaths.ShortPath(cfg.PathOf(Current.File))
            : Choices(Current, cfg) is { } c ? $"{K("Open")} next: {string.Join(" / ", c)}"
            : Current.Add ? $"{K("Open")} add an entry"
            : $"{K("Open")} change";
        string footer = _message.Length > 0 ? _message : $"{hint} · {K("Filter")} next file · {K("Search")} search · {K("Quit")} close";
        scr.Put(scr.Rows - 1, 0, TextWidth.Fit(footer, cols - 1), _message.Length > 0 ? accent : muted);
    }

    // ----------------------------------------------------------------- input
    string? Ask(string prefix, string initial = "") =>
        Prompt.Read(term, scr, cfg.PromptKeys, prefix, Draw, initial, backspaceCancels: false);

    void Edit()
    {
        var row = Current;
        if (row.Path.Length == 0) return;
        if (row.Add)
        {
            var name = Ask(row.File == Config.KeysFile ? "Keys of the new command: " : "File type (such as odt): ")?.Trim();
            if (string.IsNullOrEmpty(name)) return;
            row = new(row.File, [.. row.Path, name], row.Label + name, null);
        }
        var old = Show(row.Value);
        var text = Choices(row, cfg) is { Length: > 0 } c ? c[(Array.IndexOf(c, old) + 1) % c.Length] : Ask(row.Label + ": ", old);
        if (text == null || text == old) return;
        try
        {
            cfg.Change(row.File, row.Path, Parse(row, text));
            _message = $"Saved {row.Label}";
        }
        catch (JsonException) { _message = $"Not saved: {row.Label} is not a list"; }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { _message = "Not saved: " + e.Message; }
        _rows = Rows(cfg);
        _keys = cfg.LibraryKeys;
    }

    /// <summary>Go to the next row that fits, around the end of the list.</summary>
    bool Go(int step, Func<Row, bool> fits)
    {
        int n = _rows.Count;
        for (int i = 1; i <= n; i++)
        {
            int at = ((_cursor + step * i) % n + n) % n;
            if (!fits(_rows[at])) continue;
            _cursor = at;
            return true;
        }
        return false;
    }

    void Search(int step)
    {
        if (_query.Length > 0 && !Go(step, r => $"{r.Label}\n{Show(r.Value)}".Contains(_query, StringComparison.OrdinalIgnoreCase)))
            _message = $"Pattern not found: {_query}";
    }

    public void Run()
    {
        while (true)
        {
            Draw();
            scr.Flush();
            var k = _keys.Feed(term.ReadKey());
            if (k == Key.Resize || k == Key.None) continue;
            _message = "";
            switch (_keys.ActionOf(k))
            {
                case "Down": _cursor++; break;
                case "Up": _cursor--; break;
                case "HalfPageDown": _cursor += ListRows / 2; break;
                case "HalfPageUp": _cursor -= ListRows / 2; break;
                case "PageDown": _cursor += ListRows; break;
                case "PageUp": _cursor -= ListRows; break;
                case "Top": _cursor = 0; break;
                case "Bottom": _cursor = _rows.Count - 1; break;
                case "Filter": Go(1, r => r.Path.Length == 0); break;
                case "PrevFilter": Go(-1, r => r.Path.Length == 0); break;
                case "Open": Edit(); break;
                case "Search":
                    if (Ask("/") is { Length: > 0 } query) _query = query;
                    Search(1);
                    break;
                case "NextMatch": Search(1); break;
                case "PrevMatch": Search(-1); break;
                case "Redraw": scr.Invalidate(); break;
                case "Quit" or "ClearSearch" or "Settings": return;
            }
        }
    }
}
