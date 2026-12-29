using System.Globalization;
using System.Text;
using Folio.Browser;
using Folio.Data;
using Folio.Formats;
using Folio.Reading;
using Folio.Text;
using Folio.Tui;
using Lib = Folio.Data.Library;

namespace Folio;

public static class Program
{
    const string Usage = """
        folio — terminal ebook reader with a library

          folio                 open the library
          folio PATH            read PATH (added to the library), then show the library
          folio URL             read a web page
          folio NUMBER          read book NUMBER from the reading history (see -r)
          folio PATTERN         read the history entry that best matches PATTERN
          folio --add DIR...    watch DIR for ebooks (recursive), then open the library
          folio --folders       list watched folders
          folio -r, --history   print the reading history
          folio -d, --dump X    print the text of a book (X: path, number or pattern)
          folio --catalog [WORDS]      list Project Gutenberg, or search it, and download books
          folio --catalog URL [WORDS]  the same for another OPDS catalog, such as Calibre
          folio --tracker       print the reading tracker (goal, streak, calendar, totals)
          folio --export FILE   write all reading sessions to a CSV file
          folio --config        list the configuration files
          folio --import-epy    bring over progress, bookmarks and sessions from epy / epyl
          folio --get NAME...   install add-ons: images, web, pdf, asian-pdf, md, docs, opds, gtts, or all
          folio --get           list the add-ons
          folio --upgrade       install the latest version, also of your add-ons
          folio -v, --version

        Formats: epub, fb2, fb2.zip, mobi, azw, azw3. With add-ons: pdf, docx, doc, md, html, txt, URL,
        and the types in Converters (config.json).
        Library keys: press ? in the library; reader keys: press ? in a book.
        Data and configuration: {0}
        """;

    public static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Console.OutputEncoding = Encoding.UTF8;
        Libraries.Init();

        if (args.Length > 0 && args[0] is "-h" or "--help" or "/?")
        {
            Console.WriteLine(string.Format(Usage, AppPaths.Root));
            return 0;
        }
        if (args.Length > 0 && args[0] is "-v" or "--version")
        {
            Console.WriteLine("folio v" + typeof(Program).Assembly.GetName().Version?.ToString(3));
            return 0;
        }
        var version = Version.Parse(typeof(Program).Assembly.GetName().Version!.ToString(3));
        if (args.Length > 0 && args[0] is "--upgrade") return Upgrade.Run(version);

        Config cfg;
        try { cfg = Config.Load(); }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine("ERROR: bad config: " + e.Message);
            return 1;
        }

        Lib opened;
        try { opened = new Lib(); }
        catch (DllNotFoundException)
        {
            return Fail("folio needs SQLite. Install it, for example: apt install libsqlite3-0, dnf install sqlite-libs, apk add sqlite-libs");
        }
        using var lib = opened;
        Apply(cfg, lib);
        string startMessage = "";
        if (lib.GetMeta("epy_imported") == null && AppPaths.EpyDir is { } epyDir && args.FirstOrDefault() != "--import-epy")
        {
            try { startMessage = lib.ImportEpy(epyDir); }
            catch (Exception e) { startMessage = "Could not import epy data: " + e.Message; lib.SetMeta("epy_imported", "failed"); }
        }

        string? openFirst = null;
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "--add":
                    if (args.Length < 2) return Fail("usage: folio --add DIR...");
                    foreach (var folder in args.Skip(1))
                    {
                        try { Console.WriteLine("Watching " + lib.AddFolder(folder)); }
                        catch (ArgumentException e) { return Fail(e.Message); }
                    }
                    break;
                case "--get" or "--asian-pdf":
                {
                    int result = Libraries.Get(args[0] == "--get" ? args[1..] : ["asian-pdf"]); // --asian-pdf is the name before 0.11
                    lib.ReadAgain();
                    return result;
                }
                case "--catalog":
                    try
                    {
                        return Libraries.AddOn<ICatalog>("opds").Run(args[1..], AppPaths.Books, Console.In, Console.Out, path => AddDownloaded(lib, path));
                    }
                    catch (BookException e) { return Fail(e.Message); }
                case "--folders":
                    foreach (var f in lib.Folders()) Console.WriteLine(f);
                    return 0;
                case "--config":
                    foreach (var f in Config.Files) Console.WriteLine(Path.Combine(AppPaths.Root, f));
                    return 0;
                case "--tracker":
                    foreach (var line in TrackerView.Lines(lib, lib.Books(), cfg.Tracker)) Console.WriteLine(line);
                    return 0;
                case "--export":
                    if (args.Length != 2) return Fail("usage: folio --export FILE");
                    try { Console.WriteLine($"Exported {lib.ExportSessions(args[1])} session(s) to {args[1]}"); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return Fail(e.Message); }
                    return 0;
                case "-r" or "--history":
                    PrintHistory(lib);
                    return 0;
                case "--import-epy":
                {
                    var dir = AppPaths.EpyDir;
                    if (dir == null) return Fail("no epy data found (~/.epy)");
                    Console.WriteLine(lib.ImportEpy(dir));
                    return 0;
                }
                case "-d" or "--dump":
                {
                    if (args.Length < 2) return Fail("usage: folio --dump PATH|NUMBER|PATTERN");
                    var target = Resolve(lib, args[1..]);
                    return target == null ? 1 : Dump(target);
                }
                case ['-', ..] when !File.Exists(args[0]):
                    return Fail($"unknown option: {args[0]} (see folio --help)");
                default:
                    openFirst = Resolve(lib, args);
                    if (openFirst == null) return 1;
                    break;
            }
        }

        return RunApp(cfg, lib, openFirst, startMessage);
    }

    static int Fail(string msg)
    {
        Console.Error.WriteLine("ERROR: " + msg);
        return 1;
    }

    /// <summary>epy's argument rules: a file, a URL, a history number or a pattern.</summary>
    public static string? Resolve(Lib lib, string[] args)
    {
        if (args.Length == 1)
        {
            var a = args[0];
            if (int.TryParse(a, out int nth))
            {
                var hist = lib.History();
                if (nth >= 1 && nth <= hist.Count) return hist[nth - 1].Path;
                Console.Error.WriteLine($"ERROR: #{nth} file not found.");
                PrintHistory(lib);
                return null;
            }
            if (Ebooks.IsUrl(a)) return a;
            if (File.Exists(a))
            {
                if (!Ebooks.IsSupported(a))
                {
                    Console.Error.WriteLine($"ERROR: Format not supported. (Supported: {Ebooks.SupportedList})");
                    return null;
                }
                return Path.GetFullPath(a);
            }
            if (a.Contains('/') || a.Contains('\\'))
            {
                Console.Error.WriteLine($"ERROR: file not found: {a}");
                return null;
            }
        }
        // a mistyped option or path must not open a book that only looks similar; "title - author" is a pattern
        if (args.FirstOrDefault(a => a.StartsWith('-') && (a.Length > 1 || args.Length == 1)) is { } option)
        {
            Console.Error.WriteLine($"ERROR: unknown option: {option} (see folio --help)");
            return null;
        }
        var pattern = string.Join(' ', args);
        if (Ebooks.IsSupported(pattern))
        {
            Console.Error.WriteLine($"ERROR: file not found: {pattern}");
            return null;
        }
        var match = FuzzyMatch(lib.History(), pattern);
        if (match != null) return match.Path;
        Console.Error.WriteLine("ERROR: Found no matching ebook from history.");
        return null;
    }

    /// <summary>Like epy: difflib's matching blocks between "title - author" and the pattern.</summary>
    static Book? FuzzyMatch(List<Book> items, string pattern, double threshold = 0.5)
    {
        Book? best = null;
        double bestScore = -1;
        var p = pattern.ToLowerInvariant();
        foreach (var b in items)
        {
            var s = $"{b.Title} - {b.Author}".ToLowerInvariant();
            double score = MatchingChars(s, 0, s.Length, p, 0, p.Length) / (double)Math.Max(1, p.Length);
            if (score > bestScore) { bestScore = score; best = b; }
        }
        return bestScore >= threshold ? best : null;
    }

    static int MatchingChars(string a, int a0, int a1, string b, int b0, int b1)
    {
        // longest common substring, then recurse on both sides (SequenceMatcher.get_matching_blocks)
        int bestI = a0, bestJ = b0, bestK = 0;
        var prev = new int[b1 - b0 + 1];
        for (int i = a0; i < a1; i++)
        {
            var cur = new int[b1 - b0 + 1];
            for (int j = b0; j < b1; j++)
            {
                if (a[i] != b[j]) continue;
                int k = cur[j - b0 + 1] = prev[j - b0] + 1;
                if (k > bestK) { bestK = k; bestI = i - k + 1; bestJ = j - k + 1; }
            }
            prev = cur;
        }
        if (bestK == 0) return 0;
        return bestK + MatchingChars(a, a0, bestI, b, b0, bestJ) + MatchingChars(a, bestI + bestK, a1, b, bestJ + bestK, b1);
    }

    static void PrintHistory(Lib lib)
    {
        var items = lib.History();
        if (items.Count == 0)
        {
            Console.WriteLine("No Reading History.");
            return;
        }
        Console.WriteLine("Reading History:");
        int dig = (items.Count + 1).ToString().Length;
        int cols = 80;
        try { cols = Console.WindowWidth; } catch (IOException) { }
        for (int i = 0; i < items.Count; i++)
        {
            var b = items[i];
            string pct = (b.Total is { } p ? $"{(int)(p * 100)}%" : "N/A").PadLeft(4);
            string when = b.LastRead!.Value.ToString("hh:mmtt MMM dd", CultureInfo.InvariantCulture);
            string file = AppPaths.ShortPath(b.Path);
            string name = b.Title != null && b.Author != null ? $"{b.Title} - {b.Author} ({file})"
                : b.Title == null && b.Author != null ? $"{file} - {b.Author}" : file;
            Console.WriteLine($"{(i + 1).ToString().PadLeft(dig)} {TextWidth.Fit($"{pct} {when}: {name}", cols - dig - 2, pad: false)}");
        }
    }

    static int Dump(string path)
    {
        try
        {
            using var book = Ebooks.Open(path);
            using var stdout = Console.OpenStandardOutput();
            for (int i = 0; i < book.ChapterCount; i++)
            {
                var bytes = Encoding.UTF8.GetBytes(book.LoadChapter(i).PlainText());
                stdout.Write(bytes);
            }
            return 0;
        }
        catch (BookException e)
        {
            return Fail(e.Message);
        }
    }

    /// <summary>Pass the settings on to the parts that do not read them from <see cref="Config"/>.</summary>
    internal static void Apply(Config cfg, Lib lib, Screen? scr = null)
    {
        Ebooks.Converters = cfg.Setting.Converters ?? new();
        lib.FinishedThreshold = cfg.Tracker.FinishedThreshold;
        lib.MinSessionSeconds = cfg.Tracker.MinSessionSeconds;
        lib.ScanIgnore = cfg.Setting.ScanIgnore ?? [];
        lib.SyncFolder = cfg.Setting.SyncFolder ?? "";
        if (scr == null) return;
        scr.TrueColor = !cfg.Setting.Colors256 && Environment.GetEnvironmentVariable("FOLIO_COLORS") is not ("256" or "8bit");
        scr.Invalidate();
    }

    // ------------------------------------------------------------------ app
    static int RunApp(Config cfg, Lib lib, string? openFirst, string startMessage)
    {
        var term = new Terminal();
        try
        {
            term.Enter();
            var scr = new Screen(term);
            Apply(cfg, lib, scr);
            string message = startMessage;
            string? select = null;
            if (openFirst != null)
            {
                lib.UpsertBook(openFirst, unhide: true);
                var error = ReadBook(term, scr, cfg, lib, openFirst);
                select = Lib.PathKey(openFirst);
                if (error != null) message = error;
            }

            var view = new LibraryView(term, scr, lib, cfg, select);
            if (cfg.Setting.RescanOnStart && lib.Folders().Count > 0) view.Rescan();
            view.Message = message;
            view.Reload(select);
            if (view.Message == "" && !Libraries.HasImages && lib.GetMeta("images_hint") == null)
            {
                view.Message = "Covers and pictures need the add-on images. Run: folio --get images";
                lib.SetMeta("images_hint", Lib.Now());
            }
            while (true)
            {
                var chosen = view.Run();
                if (chosen == null) break;
                var error = ReadBook(term, scr, cfg, lib, chosen);
                view.Reload(Lib.PathKey(chosen));
                view.Message = error ?? "";
            }
            return 0;
        }
        catch (Exception e)
        {
            term.Leave();
            Console.Error.WriteLine("folio crashed: " + e);
            return 2;
        }
        finally
        {
            term.Leave();
        }
    }

    /// <summary>Open and read one book; returns an error message, or null.</summary>
    static string? ReadBook(Terminal term, Screen scr, Config cfg, Lib lib, string path)
    {
        scr.Resize();
        scr.Base = Style.Default;
        scr.Clear();
        int mid = (scr.Rows - 1) / 2;
        scr.Put(mid, 0, TextWidth.Center("⌛", scr.Cols));
        scr.Put(mid + 1, 0, TextWidth.Center("initializing ebook", scr.Cols));
        scr.Flush();

        IEbook book;
        try
        {
            book = Ebooks.Open(path);
        }
        catch (BookException e)
        {
            if (e.AddOn is { } addOn && Offer(term, scr, cfg, addOn))
            {
                try { Libraries.Download(addOn); }
                catch (BookException failed) { return failed.Message.Replace('\n', ' '); }
                lib.ReadAgain();
                return ReadBook(term, scr, cfg, lib, path);
            }
            return e.Message.Replace('\n', ' ');
        }
        using (book)
        {
            if (book.ChapterCount == 0) return "The book has no readable contents";
            lib.UpsertBook(path, unhide: true);
            var key = Lib.PathKey(path);
            string? syncError = null;
            try
            {
                if (lib.NewerPosition(key) is { } offer)
                {
                    var answer = Ask(term, scr, $"{offer.Computer}: {offer.There} ({offer.Entry.Time.ToLocalTime():yyyy-MM-dd HH:mm}). This computer: {offer.Here}.",
                        $"Continue as on {offer.Computer}? ({cfg.WindowKeys.First("Yes")} = yes, {cfg.WindowKeys.First("No")} = no)");
                    if (cfg.WindowKeys.Is("Yes", answer)) lib.Accept(key, offer);
                    else if (cfg.WindowKeys.Is("No", answer)) lib.Refuse(key, offer); // another key: folio asks again next time
                }
                syncError = lib.SyncError;
                new ReaderView(term, scr, cfg, lib, book).Run();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // a broken book must not take the library down with it
                return "Reader error: " + e.Message.Replace('\n', ' ');
            }
            return lib.SyncError ?? syncError;
        }
    }

    internal static void AddDownloaded(Lib lib, string path)
    {
        var (title, author, tags) = Ebooks.ReadMetadata(path);
        lib.UpsertBook(path, title, author, unhide: true, tags: tags);
    }

    /// <summary>Runs <paramref name="get"/>. If it needs an add-on, ask to download it and run it again.</summary>
    /// <exception cref="BookException">The user said no, or the download failed.</exception>
    internal static T WithAddOn<T>(Terminal term, Screen scr, Config cfg, Func<T> get)
    {
        try { return get(); }
        catch (BookException e) when (e.AddOn is { } addOn && Offer(term, scr, cfg, addOn))
        {
            Libraries.Download(addOn);
            return get();
        }
    }

    /// <summary>Ask to download an add-on.</summary>
    static bool Offer(Terminal term, Screen scr, Config cfg, string addOn)
    {
        if (!cfg.WindowKeys.Is("Yes", Ask(term, scr, $"This needs the add-on {addOn}.", $"Download it now? ({cfg.WindowKeys.First("Yes")} = yes)"))) return false;
        scr.Clear();
        scr.Put((scr.Rows - 1) / 2, 0, TextWidth.Center("downloading...", scr.Cols));
        scr.Flush();
        return true;
    }

    static Key Ask(Terminal term, Screen scr, string text, string question)
    {
        Key k;
        do
        {
            scr.Resize();
            scr.Clear();
            int mid = (scr.Rows - 1) / 2;
            scr.Put(mid, 0, TextWidth.Center(TextWidth.Fit(text, scr.Cols, pad: false), scr.Cols));
            scr.Put(mid + 1, 0, TextWidth.Center(TextWidth.Fit(question, scr.Cols, pad: false), scr.Cols));
            scr.Flush();
            k = term.ReadKey();
        } while (k == Key.Resize);
        return k;
    }
}
