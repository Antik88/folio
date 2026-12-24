using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Folio.Tui;

/// <summary>A key press. <see cref="Name"/> is what commands match on.</summary>
public readonly record struct Key(string Name, char Char = '\0')
{
    public static readonly Key Resize = new("<Resize>");
    public static readonly Key Wake = new("<Wake>");
    public static readonly Key None = new("<None>");

    public bool Is(string name) => Name == name;
    public bool IsDigit => Name.Length == 1 && Name[0] is >= '0' and <= '9';
    /// <summary>A character that can go into a text prompt.</summary>
    public bool IsText => Char != '\0' && !char.IsControl(Char);

    public override string ToString() => Name;
}

/// <summary>Raw terminal: alternate screen, VT output, key input, size.</summary>
public sealed class Terminal : IDisposable
{
    readonly Stream _out;
    bool _active;
    (int rows, int cols) _lastSize;
    uint _savedOutMode, _savedInMode;
    readonly bool _windows = OperatingSystem.IsWindows();

    /// <summary>Runs again and again while <see cref="ReadKey"/> waits, whichever window waits for the key.</summary>
    public Action? Idle { get; set; }

    public Terminal()
    {
        _out = Console.OpenStandardOutput();
    }

    public (int Rows, int Cols) Size
    {
        get
        {
            try
            {
                int rows = Console.WindowHeight, cols = Console.WindowWidth;
                if (rows > 0 && cols > 0) return (rows, cols);
            }
            catch (IOException) { }
            return (24, 80);
        }
    }

    public void Enter()
    {
        if (_active) return;
        Console.OutputEncoding = Encoding.UTF8;
        try { Console.InputEncoding = Encoding.UTF8; } catch (IOException) { }
        try { Console.TreatControlCAsInput = true; } catch (IOException) { }
        if (_windows) EnableVt();
        Write("\x1b[?1049h\x1b[?25l\x1b[H\x1b[2J");
        _lastSize = Size;
        _active = true;
    }

    public void Leave()
    {
        if (!_active) return;
        Write("\x1b[0m\x1b[2J\x1b[?25h\x1b[?1049l");
        if (_windows) RestoreModes();
        try { Console.TreatControlCAsInput = false; } catch (IOException) { }
        _active = false;
    }

    public void Dispose() => Leave();

    public void Write(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        _out.Write(bytes, 0, bytes.Length);
        _out.Flush();
    }

    public bool KeyWaiting
    {
        get
        {
            try { return Console.KeyAvailable; }
            catch (InvalidOperationException) { return false; } // input is not a console
        }
    }

    /// <summary>
    /// Wait for a key. Returns <see cref="Key.Resize"/> when the window size changes,
    /// <see cref="Key.Wake"/> when <paramref name="wake"/> says so and
    /// <see cref="Key.None"/> after <paramref name="timeoutMs"/>.
    /// </summary>
    public Key ReadKey(int timeoutMs = -1, Func<bool>? wake = null)
    {
        var sw = Stopwatch.StartNew();
        int idle = 0;
        while (true)
        {
            bool available;
            try { available = Console.KeyAvailable; }
            catch (InvalidOperationException) { available = true; }
            if (available)
            {
                var info = Console.ReadKey(intercept: true);
                var k = Translate(info);
                if (k.Name.Length > 0) return k;
                continue;
            }
            var size = Size;
            if (size != _lastSize)
            {
                _lastSize = size;
                return Key.Resize;
            }
            if (wake != null && wake()) return Key.Wake;
            if (timeoutMs >= 0 && sw.ElapsedMilliseconds >= timeoutMs) return Key.None;
            Idle?.Invoke();
            // poll fast right after activity, then relax
            Thread.Sleep(idle++ < 50 ? 8 : 25);
        }
    }

    public static Key Translate(ConsoleKeyInfo info)
    {
        var mods = info.Modifiers;
        char ch = info.KeyChar;
        // AltGr arrives as Ctrl+Alt: German AltGr+Q is "@", not Ctrl-Q
        bool ctrl = (mods & ConsoleModifiers.Control) != 0 && (mods & ConsoleModifiers.Alt) == 0;
        bool shift = (mods & ConsoleModifiers.Shift) != 0;

        switch (info.Key)
        {
            case ConsoleKey.UpArrow: return new Key("<Up>");
            case ConsoleKey.DownArrow: return new Key("<Down>");
            case ConsoleKey.LeftArrow: return new Key("<Left>");
            case ConsoleKey.RightArrow: return new Key("<Right>");
            case ConsoleKey.PageUp: return new Key("<PgUp>");
            case ConsoleKey.PageDown: return new Key("<PgDn>");
            case ConsoleKey.Home: return new Key("<Home>");
            case ConsoleKey.End: return new Key("<End>");
            case ConsoleKey.Delete: return new Key("<Del>");
            case ConsoleKey.Insert: return new Key("<Ins>");
            case ConsoleKey.Escape: return new Key("<Esc>", '\x1b');
            case ConsoleKey.Enter: return new Key("<Enter>", '\n');
            case ConsoleKey.Backspace: return new Key("<BS>", '\b');
            case ConsoleKey.Tab: return shift ? new Key("<S-Tab>") : new Key("<Tab>", '\t');
            case >= ConsoleKey.F1 and <= ConsoleKey.F12: return new Key($"<F{info.Key - ConsoleKey.F1 + 1}>");
        }

        if (ctrl && info.Key is >= ConsoleKey.A and <= ConsoleKey.Z)
            return new Key($"<C-{(char)('a' + (info.Key - ConsoleKey.A))}>", ch);
        if (ch is >= '\x01' and <= '\x1a' && info.Key is not (>= ConsoleKey.A and <= ConsoleKey.Z))
            return new Key($"<C-{(char)('a' + ch - 1)}>", ch);
        if (ch == '\0') return new Key("", '\0');
        if (ch == '\x1b') return new Key("<Esc>", ch);
        if (ch is '\r' or '\n') return new Key("<Enter>", '\n');
        if (ch == '\x7f' || ch == '\b') return new Key("<BS>", '\b');

        // Commands follow the physical key, so j/k still work with a Cyrillic (or any) layout.
        if (!char.IsAscii(ch) && char.IsLetter(ch) && info.Key is >= ConsoleKey.A and <= ConsoleKey.Z)
        {
            char latin = (char)('a' + (info.Key - ConsoleKey.A));
            if (char.IsUpper(ch) || shift) latin = char.ToUpperInvariant(latin);
            return new Key(latin.ToString(), ch);
        }
        // the "/ ?" key types ". ," in Russian and Belarusian layouts
        if (info.Key == ConsoleKey.Oem2 && ch is '.' or ',') return new Key(ch == '.' ? "/" : "?", ch);
        if (!char.IsAscii(ch) && LayoutPunct.TryGetValue(ch, out var p)) return new Key(p.ToString(), ch);
        return new Key(ch.ToString(), ch);
    }

    // Russian layout punctuation keys → their US positions (/ ? ` : etc.)
    static readonly Dictionary<char, char> LayoutPunct = new()
    {
        ['ё'] = '`', ['Ё'] = '~', ['х'] = '[', ['Х'] = '{', ['ъ'] = ']', ['Ъ'] = '}',
        ['ж'] = ';', ['Ж'] = ':', ['э'] = '\'', ['Э'] = '"', ['б'] = ',', ['Б'] = '<',
        ['ю'] = '.', ['Ю'] = '>', ['№'] = '#',
    };

    // ------------------------------------------------------------ Windows
    const int STD_OUTPUT_HANDLE = -11, STD_INPUT_HANDLE = -10;
    const uint ENABLE_PROCESSED_OUTPUT = 0x1, ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x4, DISABLE_NEWLINE_AUTO_RETURN = 0x8;

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GetStdHandle(int nStdHandle);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetConsoleMode(IntPtr h, out uint mode);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleMode(IntPtr h, uint mode);

    void EnableVt()
    {
        var h = GetStdHandle(STD_OUTPUT_HANDLE);
        if (GetConsoleMode(h, out _savedOutMode))
            SetConsoleMode(h, _savedOutMode | ENABLE_PROCESSED_OUTPUT | ENABLE_VIRTUAL_TERMINAL_PROCESSING | DISABLE_NEWLINE_AUTO_RETURN);
        var hi = GetStdHandle(STD_INPUT_HANDLE);
        GetConsoleMode(hi, out _savedInMode);
    }

    void RestoreModes()
    {
        if (_savedOutMode != 0) SetConsoleMode(GetStdHandle(STD_OUTPUT_HANDLE), _savedOutMode);
        if (_savedInMode != 0) SetConsoleMode(GetStdHandle(STD_INPUT_HANDLE), _savedInMode);
    }

    /// <summary>Hand the terminal to another program and take it back.</summary>
    public void Suspend(Action run)
    {
        ConsoleCancelEventHandler stay = (_, e) => e.Cancel = true; // Ctrl-C is for the other program
        Leave();
        Console.CancelKeyPress += stay;
        try { run(); }
        finally
        {
            Console.CancelKeyPress -= stay;
            Enter();
        }
    }
}
