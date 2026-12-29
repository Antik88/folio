# folio

A terminal ebook reader with a library and reading tracking, on .NET 10.
It is a replacement for the `epy` + `epyl` pair: the same keys and the same interface, but
one application. The library and the reader run in one process, without curses or Python.

```
folio                 library
folio PATH            read a book (it is added to the library), then the library
folio URL             read a web page
folio 3               book no. 3 from the reading history (folio -r)
folio chapaev         the book from the history that best matches the pattern
folio --add D:\Books  watch a folder (recursively)
folio --folders       list of folders
folio -r              reading history
folio -d PATH         print the text of a book
folio --catalog kafka search Project Gutenberg and download books (see Catalogs)
folio --tracker       print the reading tracker
folio --export FILE   write all reading sessions to a CSV file
folio --config        list the configuration files
folio --import-epy    bring over the progress from epy / epyl again
folio --get all       install the add-ons for pictures and more formats (see Add-ons)
folio --get           list the add-ons
folio --upgrade       install the latest version, also of your add-ons
```

Formats: EPUB (2 and 3), FB2, FB2.ZIP, MOBI, AZW, AZW3 (KF8). With add-ons: PDF, DOCX, DOC, Markdown, HTML, TXT, URL.
Other types work through a converter, see [Converters](#converters-other-file-types).

### Add-ons

The package has only the ebook formats, so it stays small (0.13 MB). Pictures and the other formats are add-ons:

| Add-on | Formats | Download |
| --- | --- | --- |
| `images` | covers in the library, and pictures in the text of a book | 0.3 MB |
| `web` | web pages, HTML files | 11 KB |
| `pdf` | PDF | 0.3 MB |
| `asian-pdf` | PDF, also in Chinese, Japanese and Korean. It contains `pdf`, so you do not need both | 1.1 MB |
| `md` | Markdown | 0.1 MB |
| `docs` | DOCX, DOC, TXT | 15 KB |
| `opds` | online catalogs of books, see [Catalogs](#catalogs) | 12 KB |
| `gtts` | read aloud with the voices of Google, see [Languages](#languages) | 10 KB |

`folio --get pdf md` installs add-ons, and `folio --get all` installs all of them. If you open a book that needs an add-on,
folio asks if it should download it. The files are in `~/.folio/addons`, and you can delete them there.

An add-on fits only its version of folio. `folio --upgrade` also downloads the new version of each add-on that you have.
If a download fails, run `folio --upgrade` again, or folio tries again when a file needs the add-on.
Before 0.12 the images were in the package. If folio already has covers, it downloads `images` by itself.

* **PDF**: folio puts the text into paragraphs that fit the window, joins split words, and removes page numbers and
  running titles. Columns, headings and lists are a guess, so a complex layout or a table can look wrong. The table of
  contents is the outline of the PDF. A scan has no text, so folio shows its pages as images.
  Some PDFs in Chinese, Japanese or Korean need character maps, which only the add-on `asian-pdf` has.
* **DOCX**: headings, lists, tables (one line per row), bold / italic / underline, footnotes and images.
* **DOC** (Word 97-2003): the text, the headings and the tables. Save the file as DOCX to get the rest.
* **Markdown**: also tables, task lists and images from the same folder. Folio does not load images from the web.
  Obsidian links, embedded images and callouts work too. In a vault, folio hides `%%comments%%` and keeps each line break.
* **HTML**: the whole page with its images from the same folder. Only a page from the web is reduced to its article.
* **TXT**: UTF-8, UTF-16, Western European and Cyrillic (Windows-1251, KOI8-R, DOS 866). Lines cut at a fixed width
  become paragraphs again, and lines such as "Chapter 1", "Kapitel 1" or "Глава 1" become headings.
  Folio also joins sentences that were broken at random places, and keeps tables and code as they are.

A scan of the watched folders skips Markdown, HTML and TXT, because most of these files are not books. Open one by its
path (`folio notes.md`) and it goes into the library, or change `ScanIgnore` in `config.json`.

PDF uses the PdfPig library, images use ImageSharp (both Apache License 2.0) and Markdown uses Markdig. Folio parses everything else
with its own code: EPUB/FB2 — zip + XML, HTML — its own error-tolerant parser,
MOBI/AZW3 — its own PalmDOC/HUFF-CDIC decoder and KF8 assembly (without KindleUnpack).
Books with DRM do not open.

From a web page, folio shows only the article: no menus, cookie banners, share buttons, related links,
comments or footers (a small version of the scoring in Mozilla Readability). If it finds no article, it
shows the whole page. It does not run JavaScript, so a page that loads its text by script stays empty.

### Catalogs

`folio --catalog` needs the add-on `opds`. It prints a numbered list of an online catalog (OPDS 1) and waits for your answer:

```
folio --catalog                                   Project Gutenberg
folio --catalog kafka                             search it
folio --catalog http://localhost:8080/opds        another catalog, for example the content server of Calibre
folio --catalog http://localhost:8080/opds kafka  search that catalog
```

Type the number of a category to open it, or the number of a book to download it. `/words` searches, `n` shows the next page,
`b` goes back and `q` quits. Folio takes the best format (EPUB, then AZW3, MOBI, FB2 and PDF), saves the book in `~/.folio/books`
and adds it to the library. Catalogs that need a login do not work.

In the library, `O` opens Project Gutenberg. `:catalog kafka` searches it, and `:catalog http://localhost:8080/opds` opens another catalog.

## Installation

You need the .NET 10 SDK. On Linux, folio also needs the SQLite library of the system (`libsqlite3-0`, `sqlite-libs`).
Install folio once:

```powershell
irm https://raw.githubusercontent.com/Antik88/folio/main/install.ps1 | iex
```

On Linux and macOS:

```sh
curl -fsSL https://raw.githubusercontent.com/Antik88/folio/main/install.sh | sh
```

Upgrade: `folio --upgrade`. Close other folio windows first, because Windows locks the files of a running program.
Versions before 0.9.0 do not have this command: run the install command again.
Uninstall: `dotnet tool uninstall -g Folio.Reader`.

To install your own build:

```
dotnet pack src\Folio -c Release -o nupkg
dotnet tool update -g Folio.Reader --source nupkg
folio --get all --from src\Folio\obj\Release\net10.0\libraries
```

Or a self-contained exe that does not need .NET installed:
`dotnet publish src\Folio -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`.

### Releases

Increase `<Version>` in `Folio.csproj` and push it to `main`. GitHub Actions runs the tests, builds the package and
publishes it as a release (`.github/workflows/release.yml`), with the add-ons for `folio --get`. A version that already has a release is skipped.

`dotnet pack` runs `build/pack.cs`, which compresses folio, and removes unused code from the libraries of the add-ons. The package
starts `src/Launcher`, which opens the compressed folio. The workflow runs the tests again with these files, and it stops if the
package is not smaller than `epy-reader`.

## Moving from epy / epyl

On the first start, folio automatically takes the following from `~/.epy`:

* from `states.db` (epy) — history, progress, positions in books and bookmarks;
* from `library.db` (epyl) — folders, read/unread marks, hidden books and reading sessions;
* from `configuration.json` — settings and key bindings.

Folio only reads the epy files, and epy continues to work as before. Positions are transferred
in relative form (percentage of the chapter), because the text wraps into lines
a little differently than in epy.

## Library (`?` inside)

| Keys | Action |
| --- | --- |
| `j` `k` (with a count, `5j`) | down / up |
| `gg` `G` `12G` | first / last / book 12 |
| `Ctrl-d` `Ctrl-u` `Ctrl-f` `Ctrl-b` | half a page / a page |
| `H` `M` `L` | top / middle / bottom of the screen |
| `l` `o` `Enter` | open |
| `/` `n` `N` `Esc` | live search (title, author, tags, file name), next, previous, clear |
| `f` / `Tab` | filter: all → reading → unread → finished |
| `s` / `S` | sort (recent, title, author, progress, added) / reverse order |
| `i` | details panel |
| `c` | covers on / off |
| `t` | reading tracker: goal, streak, calendar, totals |
| `,` | settings: see and change every value of the settings files |
| `m` / `U` | finished / unread |
| `r` | set the total progress back to the current position |
| `R` | reset progress (with confirmation; bookmarks and sessions stay) |
| `dd` / `u` | remove from the list (progress is kept) / restore |
| `D` | delete the book: file to the Recycle Bin, progress and bookmarks deleted (with confirmation; sessions stay) |
| `T` | your own tags for the book, with commas between them |
| `a` / `Ctrl-r` | add a folder / rescan |
| `O` | find and download free books online, see [Catalogs](#catalogs) |
| `:` | `:q` `:add DIR` `:rmdir DIR` `:folders` `:rescan` `:sort NAME` `:filter NAME` `:tag NAME` `:tag` `:catalog WORDS` `:N` `:import` `:export FILE` `:settings` |
| `q` `ZZ` | quit |

Folio reads tags from the files: EPUB subjects, FB2 genres, MOBI subjects, PDF and DOCX keywords, and the `tags:` list at the
start of a Markdown file (in an Obsidian vault also each `#tag`). `T` adds your own tags, and a new scan does not change them.
`:tag fantasy` shows only the books with "fantasy" in a tag, `Esc` shows all books again, and `:tag` lists all tags.

## Reader (`?` inside)

The keys are the same as in epy: `j`/`k` line, `h`/`l`/space/arrows page, `Ctrl-d`/`Ctrl-u`
half a screen, `H`/`L` previous/next chapter, `g`/`G` start/end of the chapter, `t`
table of contents, `/` regular expression search (`n`/`N` continue through the book), `b`/`B`
bookmarks, `m`+digit / `` ` ``+digit set a mark / jump to it, `+`/`-`/`=` text width
(`60=` — exactly 60), `D` two columns, `w` bold word starts, `F` focus mode, `c` color theme (`0c` `1c` `2c`, see `theme.json`), `s` progress on / off,
`o` open an image, `d` dictionary (sdcv/dict/wkdict), `!` read aloud, `M` metadata,
`q`/`Esc` back to the library. You can put a count before a command (`5j`, `3l`).

`w` prints the start of each word in bold: "**rea**ding **i**s **eas**ier". Some people find such text easier to follow.
It does not change headings, code, and languages without spaces between the words. The terminal must show bold text.

`F` makes all paragraphs dim except the current one. `j` and `k` then go to the next and the previous paragraph, and the page
moves when it is necessary. After a page turn or a jump, the first paragraph of the page is the current one.

The top right corner shows two values. `total` is the furthest point that you reached, and it does not go down
when you go back. `now` is the current page. `r` sets the total to the current position, for example after a jump
with `G`. `R` resets both and goes to the start of the book (with confirmation; bookmarks and sessions stay).
The library and the tracker show the total. If the margin is too narrow, only the numbers are visible.

Commands are bound to physical keys, so they also work with a Russian or Belarusian keyboard layout.

Folio saves the position every 30 seconds (`AutosaveSeconds`), also when you press no key, so a closed window or a crash
loses at most the last pages.
A book opens at its `total`. A finished book opens at the last position, so you can read it again.

## Covers

Covers need the add-on `images` (`folio --get images`). The details panel shows the cover with `▀` half blocks in 24-bit color (two pixels
per character), so no graphics protocols are necessary: it works in Windows Terminal,
conhost, Alacritty, and inside tmux/psmux. Folio extracts covers from the file in the background
and caches them in `~/.folio/covers`. Books without a cover get a "cloth binding" with the title.
To turn covers off: `c` in the library or `FOLIO_COVERS=0`. For 256 colors instead of
truecolor: `"Colors256": true` or `FOLIO_COLORS=256`.

## Languages

* Letters stored in two parts (`у` + breve, `u` + diaeresis) are joined, so Belarusian `ў`, `ё`, `й`
  and German `ü`, `ö`, `ä` display correctly and a search finds them.
* Soft hyphens are invisible. Where a word is split at one, folio shows a `-`, and a search still
  finds the whole word.
* `!` (read aloud, Windows) uses a voice for the language of the book if one is installed. Cyrillic text
  without such a voice gets a Russian voice.
* The add-on `gtts` reads with the voices of Google Translate, as gTTS does: `folio --get gtts`, then set `PreferredTTSEngine` to `gtts`.
  It needs the internet and sends the text of each page to Google. Without this setting, folio uses it only if it finds no other
  engine. On Linux it needs `mpv`, `ffplay` or `mpg123`. For another language than the one of the book: `"TTSEngineArgs": ["ru"]`.
  This is not an official service of Google, so it can stop working.
* Characters typed with AltGr on a German keyboard work in searches and commands.

## Reading tracking

`t` in the library (or `folio --tracker`) shows today's reading against the daily goal, the streak,
totals for the week, month and year, a calendar, and the books in progress. The library header shows
today and the streak. A day counts for the streak when it reaches the goal, and today does not break
the streak until it is over. `folio --export FILE` writes all sessions as CSV for a spreadsheet.

* Everything is stored in `~/.folio/folio.db` (SQLite): books, positions, bookmarks, sessions, folders.
* A session is one opening of a book. A session shorter than 5 seconds (`MinSessionSeconds`) does not count.
* Time is counted by activity: a pause without key presses longer than `IdleMinutes` (10 minutes)
  does not count, so a book that you forgot to close does not add hours. Reading aloud always counts.
* A book is "finished" from 99 % (`FinishedThreshold`) or after `m`.
* "Time left" is the length of the remaining text divided by your reading speed: on this book after 10 minutes
  of reading, otherwise on all books, otherwise 200 words per minute. A jump, or a page that stays open for
  a long time, does not change the speed. The time appears after you open the book for the first time.

### Sync: the same book on two computers

Folio can share your progress through a folder that OneDrive, Dropbox, Syncthing or a similar program copies between your
computers. It needs no login. Set `SyncFolder` in `config.json` (or with `,`) to this folder on each computer.

If another computer has a newer position, folio shows both positions when you open the book, and asks which one you want.
After `n` it does not ask again for that position. After `y` you continue there, with the total and the finished mark.

* The book must be the same file on both computers. The name and the folder can be different.
* Folio does not copy the books, the bookmarks and the reading time.
* The library shows the progress of another computer only after you open the book and answer `y`.
* Each computer writes one file, `folio-….json`. It contains the titles of your books and the addresses of web pages.

## Settings

Each topic has its own file in `~/.folio` (the `FOLIO_HOME` variable changes the path;
`folio --config` lists the files). Folio creates the files on the first start with all settings in
them, and reads them at the start of the program. If a file has an error, folio names the file
and stops. It does not overwrite that file.

`,` in the library (or `:settings`) opens the settings page. It lists every file with its values, and you can change them there:

* `Enter` switches a value with fixed choices (`true` / `false`, the sort order) to the next one. For other values it
  opens an input line. Separate the items of a list with commas.
* `Tab` goes to the next file. `/`, `n` and `N` search in the names and values. `q` or `Esc` closes the page.
* `(add)` makes a new entry in `Converters` or `Commands`. An empty value removes the entry.
* Folio saves each change at once, and does not accept a value that does not fit. Changes to the reader apply to the next
  book that you open.
* To add or remove a color theme, edit `theme.json`.

Folio remembers the view that you choose with a key: the filter, the sort order, the details panel and the covers in
the library, and the color theme, the two columns, the progress, the bold word starts and the focus mode in the reader. It writes only that value into the file.

A `config.json` from an older version is split into the new files automatically. The old file is kept as
`config.old.json`.

The reader settings of an older `config.json` move to `reader.json` automatically.

### `reader.json`: the reader

| Setting | Default | |
| --- | --- | --- |
| `DefaultTextWidth` | 80 | text width for a new book, and for the `=` key |
| `ParagraphGap` | true | an empty line between paragraphs |
| `ParagraphIndent` | 0 | spaces before the first line of a paragraph |
| `HeadingAlign` | Center | `Center` or `Left` |
| `ImagesInText` | true | images inside the text: sharp in WezTerm, half blocks elsewhere; off shows only `[IMAGE]` |
| `ChapterEnd` | `***` | text at the end of a chapter, `""` — nothing |
| `BoldWordStarts` | false | the start of each word is bold (`w`) |
| `FocusMode` | false | all paragraphs are dim except the current one (`F`) |
| `StartWithDoubleSpread` | false | two columns (`D`) |
| `SpreadMargin` / `SpreadGap` | 10 / 7 | empty columns at the edges / between the two columns |
| `SeamlessBetweenChapters` | true | scroll through the whole book as one text; false stops at the end of each chapter |
| `PageOverlap` | 0 | lines of the old page that stay visible after a page turn |
| `ShowProgressIndicator` | true | total and current progress in the reader (`s`) |
| `AutosaveSeconds` | 30 | how often the position is saved while a book is open |
| `DefaultViewer`, `DictionaryClient` | auto | programs for images and the dictionary |
| `PreferredTTSEngine`, `TTSEngineArgs` | | `sapi` (Windows), `espeak-ng`, `espeak`, `mimic`, `pico2wave`, `gtts` (add-on) |

For a page like in a printed book, set `"ParagraphGap": false` and `"ParagraphIndent": 3`.

### `config.json`: library and terminal

| Setting | Default | |
| --- | --- | --- |
| `LibraryFilter` | all | `all`, `reading`, `unread`, `finished` |
| `LibrarySort` / `LibraryReverseSort` | recent / false | `recent`, `title`, `author`, `progress`, `added` |
| `ShowDetails` / `DetailsWidth` | true / 42 | the details panel |
| `Covers` / `CoverHeight` | true / 16 | covers in the details panel |
| `SyncFolder` | | a shared folder for the progress, see [Sync](#sync-the-same-book-on-two-computers) |
| `RescanOnStart` | true | look for new books in the watched folders |
| `ScanIgnore` | txt, md, markdown, html, htm | file types that a scan of the folders skips |
| `Converters` | | commands that open other file types |
| `Colors256` | false | 256 colors instead of truecolor |

#### Converters: other file types

A converter is a program that prints a file as HTML or as text. Folio reads what it prints:

```json
"Converters": {
  "odt": "pandoc -t html {file}",
  "rtf": "pandoc -t html {file}",
  "djvu": "djvutxt {file}"
}
```

You install the programs yourself. Folio runs the converter each time you open the book, and stops it after 5 minutes.
The library shows the file name until you open the book. A converter for a type that folio knows, such as `pdf`, replaces
folio's own reader for it. HTML from a converter needs the add-on `web`, and text needs `docs`. The rules for a command line are the same as in [Commands](#commands-your-own-programs).

### `theme.json`: colors

A color is `"default"` (from the terminal), a number from 0 to 255 (xterm palette) or `"#rrggbb"`.
`Reader` is a list of themes, and `c` cycles through them. You can change them and add new ones.
`Start` is the name of the current theme. `Library` has the colors of the library.

| Reader color | |
| --- | --- |
| `Foreground`, `Background`, `Heading` | the text |
| `SelectionForeground` / `SelectionBackground` | the selected row of a list, the current search result |
| `StatusForeground` / `StatusBackground` | messages and prompts in the bottom row |
| `CodeForeground`, `CodeBackground`, `CodeComment`, `CodeString`, `CodeKeyword` | code |

`Library` also has `SelectionForeground` / `SelectionBackground`. If both colors of a selection or a status are
`"default"`, folio reverses the colors of the text.

Folio fills the `Code` colors that you do not set, and writes them into the file. The background is a little lighter
than `Background` for a dark theme and a little darker for a light one, and the text colors are readable on it. If you
change `Background` later, remove the `Code` lines to get new ones. The `default` theme cannot know the background of
the terminal, so its code is light text on dark gray (`"#3b3b3b"`), which is also readable on a light terminal.
A `CodeBackground` of `"default"` shows code without its own background.

```json
{
  "Start": "sepia",
  "Reader": [
    { "Name": "default" },
    { "Name": "sepia", "Foreground": "#5b4636", "Background": "#f4ecd8", "Heading": "#8b2500", "CodeBackground": "#e6dcc3" }
  ]
}
```

### `keys.json`: key bindings

The file lists every action of folio with all its keys. To add a key, write it after the others, separated by a space:

```json
{
  "Reader": { "ScrollDown": "j <Down> <C-n>", "BeginningOfCh": "gg <Home>" },
  "Library": { "Sort": "s gs" }
}
```

| Section | Where |
| --- | --- |
| `Reader` | an open book; the names are the same as in `Keymap` in epy |
| `Library` | the list of books |
| `Windows` | delete in the bookmarks, and yes / no in questions |
| `Prompt` | the line where you type a search or a name |
| `Commands` | your own programs in an open book, see below |

* A key is a character (`j`), a name (`<Space>`, `<Enter>`, `<Esc>`, `<Tab>`, `<S-Tab>`, `<BS>`, `<Del>`, `<Ins>`, `<Up>`,
  `<Down>`, `<Left>`, `<Right>`, `<PgUp>`, `<PgDn>`, `<Home>`, `<End>`, `<F1>` to `<F12>`) or Ctrl with a letter (`<C-d>`).
* `gg` is two keys, one after the other. This works in `Reader` and `Library`.
* Your key wins if it is also a default key of another action. `""` switches an action off.
* A binding cannot start with a digit, because digits are counts (`5j`).
* You can always leave: without a key, `Quit` and `Cancel` use `<C-c>`, and `Accept` uses `<Enter>`.
* If a key name is wrong, folio names it and stops.

A file from an older version gets the missing actions and keys at the next start. Your own keys stay.

#### Commands: your own programs

`Commands` runs a program from an open book. Here the key comes first:

```json
"Commands": {
  "gt": "trans -b {word}",
  "<F5>": "!nvim {file}",
  "<F6>": "notepad {file} &"
}
```

| Command line | |
| --- | --- |
| `program` | folio waits and shows what the program prints. `q` stops it |
| `!program` | the program gets the terminal until it ends |
| `program &` | the program starts, and folio does not wait for it |

| Value | |
| --- | --- |
| `{word}` | folio asks you for it |
| `{text}` | the text on the screen |
| `{file}` `{title}` `{author}` | the book |
| `{chapter}` `{percent}` | where you are |

* A key of a command wins over all other actions of that key. The help (`?`) lists your commands.
* Put an argument with spaces in quotes: in JSON, `\"two words\"`.
* Folio does not use a shell, so `|` and `>` do not work. Write a script for that, and give it the values as arguments.
* Do not put a value into code, such as `sh -c "echo {text}"` or `pwsh -Command`. The shell would run the text of a book.
* A `.cmd` or `.bat` program does not start if a value contains `"`, `%`, `&`, `|`, `<`, `>`, `^` or a line break.

### `tracker.json`: goals and time tracking

| Setting | Default | |
| --- | --- | --- |
| `DailyGoalMinutes` | 20 | 0 — no goal, any reading keeps the streak |
| `YearlyGoalBooks` | 0 | books to finish per year, 0 — no goal |
| `WeekStart` | Monday | first day of the week |
| `CalendarWeeks` | 26 | length of the calendar, up to 53 |
| `IdleMinutes` | 10 | idle threshold for time tracking |
| `MinSessionSeconds` | 5 | shorter sessions are not recorded |
| `FinishedThreshold` | 0.99 | progress from which a book is finished |

## Differences from epy

* There is no mouse support (`MouseSupport`) and no page turn animation (`PageScrollAnimation`;
  epy on Windows also turns it off).
* `R` in the reader resets the progress. `q` returns to the full library, not to a small history list.
* Empty lines between paragraphs are not duplicated, `<br>` inside a paragraph is a line break
  without an empty line, FB2 poems are shown in stanzas, `x²`/`H₂O` use Unicode superscripts and subscripts.
* If a search finds nothing up to the end of the book, the position returns to where the search started.

## Structure

```
src/Folio/
  Program.cs            CLI and the library ↔ reader loop
  Tui/                  terminal (VT, alt screen, input), screen buffer with frame diff, input line
  Text/                 HTML tokenizer, document model, line wrapping, character width
  Formats/              the table of formats (Ebook.cs), EPUB, FB2, MOBI/AZW/AZW3 (Formats/Mobi), and the common part of documents (TextBook.cs)
  Reading/              reader, windows (contents, bookmarks, help), other programs (commands, converters, dictionary, images, TTS)
  Browser/              library, covers, tracker window, settings page
  Data/                 SQLite storage, config files, tracker, import from epy
  Libraries.cs          loads the add-ons, folio --get
src/Launcher/           what the package starts: it opens the compressed folio
src/AddOns/             Images, Web, Pdf, Markdown and Docs: one project for each add-on
```
