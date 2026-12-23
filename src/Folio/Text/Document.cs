using System.Text;

namespace Folio.Text;

[Flags]
public enum TextStyle : byte
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Code = 8, // inline code
    Comment = 16, // these three: inside code blocks
    String = 32,
    Keyword = 64,
}

public enum BlockKind
{
    Para,     // ordinary paragraph
    Heading,  // centred, bold
    Indent,   // blockquote, epigraph, verse...
    Bullet,   // list item: " - " first line
    Pre,      // preformatted: line breaks kept, no word wrap, drawn as a panel
    Image,    // [IMAGE] placeholder
    Blank,    // an explicit empty line
    Rule,     // a scene break (<hr>)
}

/// <summary>One logical paragraph of a chapter, before wrapping.</summary>
public sealed class Block
{
    public BlockKind Kind;
    public string Text = "";
    /// <summary>Style per UTF-16 char of <see cref="Text"/>, or null when unstyled.</summary>
    public TextStyle[]? Styles;
    public string? ImageSrc;
    /// <summary>Blank line after this block (false for line breaks inside a paragraph).</summary>
    public bool GapAfter = true;
    public int Depth; // list / quote nesting, adds indentation
    /// <summary>What a list item starts with, e.g. "3."; null means a dash.</summary>
    public string? Marker;
    /// <summary>The marker with its spaces; "" when this is not a list item.</summary>
    public string Prefix => Kind == BlockKind.Bullet ? $" {Marker ?? "-"} " : "";

    public override string ToString() => $"{Kind}: {Text}";
}

/// <summary>A parsed chapter: blocks plus where its ids/anchors are.</summary>
public sealed class Document
{
    public readonly List<Block> Blocks = new();
    /// <summary>id → index of the first block at or after it.</summary>
    public readonly Dictionary<string, int> Anchors = new(StringComparer.Ordinal);

    int? _letters;

    /// <summary>Non-whitespace characters: the unit of reading progress.</summary>
    public int Letters => _letters ??= CountLetters();

    int CountLetters()
    {
        int n = 0;
        foreach (var b in Blocks)
            if (b.Kind != BlockKind.Image)
                n += CountLetters(b.Text);
        return n;
    }

    public static int CountLetters(string s)
    {
        int n = 0;
        foreach (var c in s)
            if (!char.IsWhiteSpace(c) && !char.IsLowSurrogate(c) && c != Layout.SoftHyphen) n++;
        return n;
    }

    /// <summary>Plain text, paragraphs separated by blank lines (for --dump).</summary>
    public string PlainText()
    {
        var sb = new StringBuilder();
        foreach (var b in Blocks)
        {
            if (b.Prefix.Length > 0) sb.Append(' ', 3 * b.Depth).Append(b.Prefix);
            sb.Append(b.Kind switch { BlockKind.Image => "[IMAGE]", BlockKind.Rule => Layout.RuleText, _ => b.Text.Replace("\u00AD", "") });
            sb.Append(b.GapAfter ? "\n\n" : "\n");
        }
        return sb.ToString();
    }
}

/// <summary>Collects styled text into blocks; used by the HTML and FB2 front ends.</summary>
public sealed class DocumentBuilder
{
    readonly Document _doc = new();
    readonly StringBuilder _text = new();
    readonly List<TextStyle> _styles = new();
    bool _anyStyle;
    BlockKind _kind = BlockKind.Para;
    int _depth;
    bool _kindSet;
    readonly List<string> _pendingAnchors = new();

    public TextStyle Style;
    public bool Preformatted;
    /// <summary>List marker for the next block; set by <see cref="KindProvider"/>.</summary>
    public string? Marker;

    /// <summary>Kind and nesting the current paragraph gets when its first text arrives.</summary>
    public Func<(BlockKind kind, int depth)> KindProvider = () => (BlockKind.Para, 0);

    public bool HasText => _text.Length > 0;
    public int Length => _text.Length;

    public void Anchor(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        if (_text.Length > 0)
        {
            // anchor in the middle of a paragraph: point at the paragraph
            _doc.Anchors.TryAdd(id, _doc.Blocks.Count);
        }
        else
        {
            _pendingAnchors.Add(id);
        }
    }

    public void Text(string s)
    {
        if (string.IsNullOrEmpty(s)) return;
        s = Compose(s);
        if (!Preformatted)
        {
            s = CollapseWhitespace(s);
            if (_text.Length == 0) s = s.TrimStart();
            else if (_text[^1] == ' ' && s.Length > 0 && s[0] == ' ') s = s[1..];
            if (s.Length == 0) return;
        }
        else
        {
            s = s.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
            if (_text.Length == 0) s = s.TrimStart('\n');
            if (s.Length == 0) return;
        }
        if (!_kindSet)
        {
            (_kind, _depth) = KindProvider();
            if (Preformatted) _kind = BlockKind.Pre;
            _kindSet = true;
        }
        _text.Append(s);
        for (int i = 0; i < s.Length; i++) _styles.Add(Style);
        if (Style != TextStyle.None) _anyStyle = true;
    }

    /// <summary>Replace the text from <paramref name="start"/> to the end (used for sup/sub).</summary>
    public string TextFrom(int start) => start < _text.Length ? _text.ToString(start, _text.Length - start) : "";

    public void ReplaceFrom(int start, string replacement)
    {
        if (start > _text.Length) return;
        var style = start < _styles.Count ? _styles[start] : Style;
        _text.Length = start;
        _styles.RemoveRange(start, _styles.Count - start);
        _text.Append(replacement);
        for (int i = 0; i < replacement.Length; i++) _styles.Add(style);
    }

    /// <summary>Start a new line inside preformatted text, unless there is one already.</summary>
    public void NewLine()
    {
        if (_text.Length > 0 && _text[^1] != '\n') Text("\n");
    }

    /// <summary>End the current paragraph, if any, without touching the spacing after earlier ones.</summary>
    public void Flush()
    {
        if (_text.Length > 0) Break();
    }

    /// <summary>End the current paragraph.</summary>
    public void Break(bool gapAfter = true)
    {
        string text = Preformatted || _kind == BlockKind.Pre ? _text.ToString().TrimEnd('\n', ' ') : _text.ToString().TrimEnd();
        if (text.Length > 0)
        {
            var block = new Block
            {
                Kind = _kind,
                Depth = _depth,
                Text = text,
                GapAfter = gapAfter,
                Marker = _kind == BlockKind.Bullet ? Marker : null,
                Styles = _anyStyle ? _styles.GetRange(0, text.Length).ToArray() : null,
            };
            if (_kind == BlockKind.Pre) block.Styles = CodeStyles.Add(text, block.Styles);
            AddBlock(block);
        }
        else if (!gapAfter && _doc.Blocks.Count > 0)
        {
            // <br> on an empty line: an empty line inside the paragraph
            var last = _doc.Blocks[^1];
            if (!last.GapAfter)
                AddBlock(new Block { Kind = BlockKind.Blank, GapAfter = false });
        }
        else if (gapAfter && _doc.Blocks.Count > 0)
        {
            _doc.Blocks[^1].GapAfter = true;
        }
        _text.Clear();
        _styles.Clear();
        _anyStyle = false;
        _kindSet = false;
    }

    public void Image(string src, string? alt = null)
    {
        alt = CollapseWhitespace(alt ?? "").Trim();
        Break();
        AddBlock(new Block { Kind = BlockKind.Image, ImageSrc = src, Text = alt.Length > 0 ? $"[IMAGE: {alt}]" : "[IMAGE]" });
    }

    public void Rule()
    {
        Break();
        AddBlock(new Block { Kind = BlockKind.Rule });
    }

    public void BlankLine()
    {
        Break();
        AddBlock(new Block { Kind = BlockKind.Blank, GapAfter = false });
    }

    void AddBlock(Block b)
    {
        foreach (var a in _pendingAnchors) _doc.Anchors.TryAdd(a, _doc.Blocks.Count);
        _pendingAnchors.Clear();
        _doc.Blocks.Add(b);
    }

    public Document Finish()
    {
        Break();
        foreach (var a in _pendingAnchors) _doc.Anchors.TryAdd(a, Math.Max(0, _doc.Blocks.Count - 1));
        _pendingAnchors.Clear();
        return _doc;
    }

    /// <summary>
    /// "у" + combining breve → "ў", "u" + combining diaeresis → "ü": many terminals draw
    /// the two-part form badly, and a search would not find it.
    /// </summary>
    static string Compose(string s)
    {
        if (s.AsSpan().IndexOfAnyInRange('\u0300', '\u036F') < 0) return s;
        try { return s.Normalize(); }
        catch (ArgumentException) { return s; } // broken surrogates
    }

    static string CollapseWhitespace(string s)
    {
        StringBuilder? sb = null;
        bool ws = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool isWs = c is ' ' or '\t' or '\n' or '\r' or '\f' or '\v'; // not nbsp: it must stay
            if (isWs)
            {
                if (!ws)
                {
                    if (c != ' ' && sb == null) { sb = new StringBuilder(s.Length); sb.Append(s, 0, i); }
                    sb?.Append(' ');
                }
                else if (sb == null)
                {
                    sb = new StringBuilder(s.Length);
                    sb.Append(s, 0, i);
                }
                ws = true;
            }
            else
            {
                sb?.Append(c);
                ws = false;
            }
        }
        return sb?.ToString() ?? s;
    }
}
