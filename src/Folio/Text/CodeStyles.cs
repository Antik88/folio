using System.Text.RegularExpressions;

namespace Folio.Text;

/// <summary>Marks comments, strings and keywords in a code block, for all common languages at once.</summary>
public static partial class CodeStyles
{
    // ponytail: one pattern for all languages. It can mark a word that is no keyword in this language;
    // real grammars need the language name, which many pages and most books do not give.
    [GeneratedRegex("""
        (?<comment> /\*.*?\*/ | <!--.*?--> | (?<![:\w/])//[^\n]* | (?<=^|\s)\#[ !][^\n]* | ^\s*--\s[^\n]* )
        | (?<string> `[^`]*` | "(?:\\.|[^"\\\n])*" | (?<!\w)'(?:\\.|[^'\\\n])*' )
        | (?<keyword> (?<![\w.$@-])(?:abstract|and|as|async|await|bool|boolean|break|case|catch|char|class|const|constructor|continue
            |def|default|delete|do|double|elif|else|enum|except|export|extends|extern|false|final|finally|float|fn|for|foreach|from|func|function
            |go|if|impl|implements|import|in|inject|int|interface|internal|is|lambda|let|long|match|mut|namespace|new|nil|None|not|null
            |or|override|package|private|protected|pub|public|raise|readonly|record|ref|return|sealed|select|self|static|string|struct|super|switch
            |this|throw|throws|trait|True|true|False|try|type|typeof|undefined|use|using|val|var|virtual|void|when|where|while|with|yield
            |SELECT|FROM|WHERE|JOIN|INSERT|UPDATE|DELETE|INTO|VALUES|CREATE|TABLE|AND|OR|NOT|NULL|ORDER|GROUP|BY)(?![\w-]) )
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Tokens();

    /// <summary>Preformatted text can also be a poem or a drawing.</summary>
    [GeneratedRegex(@"[;{}=]|\w\(|</|^\s*(?:#|//)", RegexOptions.Multiline)]
    private static partial Regex LooksLikeCode();

    public static TextStyle[]? Add(string text, TextStyle[]? styles)
    {
        if (!LooksLikeCode().IsMatch(text)) return styles;
        styles ??= new TextStyle[text.Length];
        foreach (Match m in Tokens().Matches(text))
        {
            var s = m.Groups["comment"].Success ? TextStyle.Comment : m.Groups["string"].Success ? TextStyle.String : TextStyle.Keyword;
            for (int i = m.Index; i < m.Index + m.Length; i++) styles[i] |= s;
        }
        return styles;
    }
}
